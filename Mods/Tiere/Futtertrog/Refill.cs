using System;
using System.Collections.Generic;
using System.Linq;
using GC.Shared;
using HarmonyLib;
using UnityEngine;

namespace GC.Server.Futtertrog;

/// <summary>
/// Nachfüllen aus Kisten (Gorduan, 10.11.2026: „Futtertröge können wie andere Objekte gleiches Essen aus benachbarten Truhen ziehen“;
/// geklärt: automatisch, Kisten in 10 m, nur das Futter, das der Trog schon hat).
///
/// Beim Besitzer des Trogs (Spieler oder dedizierter Server), je Trog alle 10 s: Jeder gemerkte Platz (Trough, gc_ft_slots)
/// wird mit seinem Futter aufgefüllt, ein leerer Platz bekommt wieder dieses Futter, bis der Stapel voll ist. Quellen sind Kisten
/// im Umkreis RefillRange, die nächste zuerst. Ausgelassen werden: andere Tröge, Kisten mit dem Automatik-Schloss von
/// GC_Schloesser (GcKeys.ChestNoAuto), fixierte Items (Gc.IsLocked), Kisten, die jemand offen hat, Karren, Schiffe, Gräber und
/// nicht gebaute Behälter, private Kisten anderer und Kisten in fremden Schutzbereichen: Es zählt, ob der Erbauer des Trogs
/// sie öffnen dürfte (Valheims Container.CheckAccess und PrivateArea, nur ohne eigenen Spieler auch auf dem Server).
/// KeepOneInChest (Standard an) lässt wie GC_Kisten von jeder Sorte ein Stück in der Kiste.
///
/// Mehrspieler: Eine Kiste ändert nur ihr Besitzer. Der Trog-Besitzer fragt jede fremde Kiste an (AskRpc). Ihr Besitzer
/// antwortet wie bei Valheims RPC_RequestStack: Hat niemand sie offen und darf der Erbauer des Trogs sie öffnen, schickt er erst
/// seinen neuesten Stand, gibt den Besitz ab (SetOwner) und antwortet dann (ReplyRpc). Das ist die sichere Übergabe wie beim
/// Öffnen (vgl. Kern\Features\GraveTakeAll.cs). Umgeräumt wird erst, wenn die Kiste wirklich uns gehört, nach Load() mit dem
/// neuesten Stand; was nicht in 4 s kommt, bleibt außen vor. Eigene RPCs statt RPC_RequestStack (Review 10.11.2026): Valheims
/// Antwort trägt keine Kennung, ein Abfangen hätte auch die Antwort auf „Stapel ablegen“ des Spielers an derselben Kiste
/// verschluckt, und eine zu späte Antwort hätte Valheim das Inventar des Spielers in die Kiste legen lassen.
/// </summary>
internal static class Refill
{
	/// <summary>So oft füllt jeder Trog nach.</summary>
	internal const float Interval = 10f;

	/// <summary>So lange wartet ein Nachfüllen auf Antworten und Besitzwechsel der Kisten.</summary>
	private const float WaitSeconds = 4f;

	/// <summary>So lange gehört eine Antwort noch zu ihrer Anfrage (eine spätere ändert nichts mehr).</summary>
	private const float LateSeconds = 15f;

	/// <summary>Anfrage an den Besitzer einer Kiste (Spieler-ID des Trog-Erbauers) und seine Antwort (ja/nein).</summary>
	private const string AskRpc = "GC_FeedTroughChestAsk";
	private const string ReplyRpc = "GC_FeedTroughChestReply";
	private static readonly int AskHash = AskRpc.GetStableHashCode();
	private static readonly int ReplyHash = ReplyRpc.GetStableHashCode();

	/// <summary>Alle geladenen Behälter (Container.Awake), damit der Trog Kisten ohne Physik-Abfrage findet.</summary>
	internal static readonly HashSet<Container> Chests = new();

	internal sealed class Job
	{
		public List<Container> Sources = new();
		public HashSet<Container> Waiting = new();
		public HashSet<Container> Granted = new();
		public float Until;
	}

	private sealed class Asked
	{
		public Trough? Trough;
		public float Until;
	}

	private static readonly Dictionary<Container, Asked> Questions = new();
	private static float nextCleanup;

	/// <summary>Jedes Bild (Troughs.Tick): laufende Anfragen beenden, fällige Tröge nachfüllen.</summary>
	internal static void Tick()
	{
		float now = Time.time;
		if (now >= nextCleanup)
		{
			nextCleanup = now + 5f;
			Chests.RemoveWhere(chest => chest == null);
			foreach (Container chest in Questions.Where(q => q.Key == null || q.Value.Until < now).Select(q => q.Key).ToList())
			{
				Questions.Remove(chest);
			}
		}
		for (int i = Trough.All.Count - 1; i >= 0; i--)
		{
			Trough trough = Trough.All[i];
			if (trough == null)
			{
				continue;
			}
			if (trough.Job != null)
			{
				Continue(trough, now);
				continue;
			}
			if (now < trough.NextRefill)
			{
				continue;
			}
			trough.NextRefill = now + Interval;
			Start(trough, now);
		}
	}

	private static bool Allowed(Trough trough) =>
		Troughs.On && Troughs.RefillEnabled.Value && trough.Valid && trough.View!.IsOwner() && !trough.Box!.IsInUse();

	private static bool Owned(Container? chest) => chest != null && chest.m_nview != null && chest.m_nview.IsValid() && chest.m_nview.IsOwner();

	/// <summary>Was fehlt, und welche Kisten es haben; fremde Kisten anfragen, eigene gleich nutzen.</summary>
	private static void Start(Trough trough, float now)
	{
		if (!Allowed(trough))
		{
			return;
		}
		trough.Box!.Load();
		HashSet<string> wanted = Wanted(trough);
		if (wanted.Count == 0)
		{
			return;
		}
		long creator = trough.Piece != null ? trough.Piece.GetCreator() : 0L;
		List<Container> sources = Candidates(trough, wanted, creator);
		if (sources.Count == 0)
		{
			return;
		}
		Job job = new() { Sources = sources, Until = now + WaitSeconds };
		foreach (Container chest in sources)
		{
			if (Owned(chest) || Questions.ContainsKey(chest))
			{
				continue; // eigene Kiste, oder schon für einen anderen Trog angefragt (zählt dann, wenn sie bis dahin uns gehört)
			}
			long owner = chest.m_nview.GetZDO().GetOwner();
			if (owner == 0L)
			{
				continue; // ohne Besitzer ginge die Anfrage an alle
			}
			Questions[chest] = new Asked { Trough = trough, Until = now + LateSeconds };
			job.Waiting.Add(chest);
			chest.m_nview.InvokeRPC(owner, AskRpc, creator);
		}
		if (job.Waiting.Count == 0)
		{
			Move(trough, sources);
			return;
		}
		trough.Job = job;
	}

	/// <summary>Alle geantwortet und die zugesagten Kisten gehören uns, oder die Frist ist um: umräumen mit dem, was uns gehört.</summary>
	private static void Continue(Trough trough, float now)
	{
		Job job = trough.Job!;
		bool waiting = job.Waiting.Count > 0 || job.Granted.Any(chest => chest != null && !Owned(chest));
		if (waiting && now < job.Until)
		{
			return; // der Besitzwechsel kommt mit den Weltdaten, kurz nach der Antwort
		}
		trough.Job = null;
		if (Allowed(trough))
		{
			Move(trough, job.Sources);
		}
	}

	/// <summary>
	/// Beim Besitzer der Kiste (AskRpc), wie Valheims RPC_RequestStack: nein, wenn wir nicht Besitzer sind, jemand sie offen hat
	/// oder der Erbauer des Trogs sie nicht öffnen darf; sonst neuesten Stand schicken, Besitz abgeben, dann antworten.
	/// </summary>
	private static void OnAsk(Container chest, long sender, long playerId)
	{
		ZNetView view = chest.m_nview;
		if (view == null || !view.IsValid())
		{
			return;
		}
		bool granted = false;
		if (view.IsOwner())
		{
			bool busy = (chest.IsInUse() || (chest.m_wagon != null && chest.m_wagon.InUse())) && sender != ZNet.GetUID();
			if (!busy && AskedByTrough(chest, sender, playerId))
			{
				ZDOMan.instance.ForceSendZDO(sender, view.GetZDO().m_uid);
				view.GetZDO().SetOwner(sender);
				granted = true;
			}
		}
		view.InvokeRPC(sender, ReplyRpc, granted);
	}

	/// <summary>
	/// Codex review 30.12.2026: the sender only names the builder. The owner of the chest checks the rest itself: a trough of that
	/// builder in range that belongs to the sender, and the same rules as at the asking side (built chest, privacy, wards).
	/// </summary>
	private static bool AskedByTrough(Container chest, long sender, long creator)
	{
		float range = Troughs.RefillRange.Value + 0.5f;
		return Usable(chest, creator) && Trough.All.Any(trough => trough != null && trough.Valid && trough.Piece != null
			&& trough.Piece.GetCreator() == creator && trough.View!.GetZDO().GetOwner() == sender
			&& (trough.transform.position - chest.transform.position).sqrMagnitude <= range * range);
	}

	/// <summary>Antwort eines Kisten-Besitzers (ReplyRpc). Nur „ja“ auf eine eigene, offene Anfrage zählt; umgeräumt wird ohnehin nur, was uns gehört.</summary>
	private static void OnReply(Container chest, bool granted)
	{
		if (!Questions.TryGetValue(chest, out Asked asked))
		{
			return;
		}
		Questions.Remove(chest);
		Job? job = asked.Trough != null ? asked.Trough.Job : null;
		if (job != null && job.Waiting.Remove(chest) && granted)
		{
			job.Granted.Add(chest);
		}
	}

	/// <summary>Beim Laden jedes Behälters: in die Liste, Anfrage und Antwort anmelden (mehrere Behälter an einem ZNetView: nur einmal).</summary>
	internal static void Register(Container chest)
	{
		ZNetView? view = chest.m_nview;
		if (view == null || view.GetZDO() == null)
		{
			return;
		}
		Chests.Add(chest);
		if (!view.m_functions.ContainsKey(AskHash))
		{
			view.Register<long>(AskRpc, (sender, playerId) => OnAsk(chest, sender, playerId));
		}
		if (!view.m_functions.ContainsKey(ReplyHash))
		{
			view.Register<bool>(ReplyRpc, (sender, granted) => OnReply(chest, granted));
		}
	}

	// ------------------------------------------------------------------ Was, woher

	/// <summary>Prefabs der gemerkten Plätze, auf denen noch etwas Platz ist (leer oder Stapel nicht voll, nicht rot fixiert).</summary>
	private static HashSet<string> Wanted(Trough trough)
	{
		HashSet<string> wanted = new();
		Inventory inventory = trough.Inventory;
		foreach (KeyValuePair<(int X, int Y), string> slot in trough.Slots())
		{
			if (!Troughs.IsFoodPrefab(slot.Value))
			{
				continue;
			}
			ItemDrop.ItemData? there = inventory.GetItemAt(slot.Key.X, slot.Key.Y);
			if (there == null || (Trough.PrefabOf(there) == slot.Value && TakesMore(there)))
			{
				wanted.Add(slot.Value);
			}
		}
		return wanted;
	}

	/// <summary>Darf auf diesen Stapel noch etwas? Nicht voll und nicht rot fixiert (Vorgabe von GC_Schloesser).</summary>
	private static bool TakesMore(ItemDrop.ItemData stack) => stack.m_stack < stack.m_shared.m_maxStackSize && !Gc.IsHardLocked(stack);

	/// <summary>Kisten im Umkreis, die der Erbauer des Trogs öffnen dürfte und die gesuchtes Futter übrig haben, die nächste zuerst.</summary>
	private static List<Container> Candidates(Trough trough, HashSet<string> wanted, long creator)
	{
		Vector3 center = trough.transform.position;
		float range = Troughs.RefillRange.Value;
		float max = range * range;
		List<KeyValuePair<Container, float>> found = new();
		foreach (Container chest in Chests)
		{
			if (chest == null || chest == trough.Box)
			{
				continue;
			}
			float distance = (chest.transform.position - center).sqrMagnitude;
			if (distance > max || !Usable(chest, creator))
			{
				continue;
			}
			Inventory inventory = chest.GetInventory();
			if (inventory.GetAllItems().Any(item => !Gc.IsLocked(item) && wanted.Contains(Trough.PrefabOf(item)) && Spare(inventory, item.m_shared.m_name) > 0))
			{
				found.Add(new KeyValuePair<Container, float>(chest, distance));
			}
		}
		found.Sort((a, b) => a.Value.CompareTo(b.Value));
		return found.Select(entry => entry.Key).ToList();
	}

	/// <summary>Darf der Trog aus diesem Behälter nehmen?</summary>
	private static bool Usable(Container chest, long creator)
	{
		ZNetView? view = chest.m_nview;
		if (view == null || !view.IsValid() || chest.GetInventory() == null)
		{
			return false;
		}
		if (Trough.ByInventory.ContainsKey(chest.GetInventory()) || Gc.IsAutoLocked(chest))
		{
			return false; // andere Tröge; Automatik-Schloss (GC_Schloesser)
		}
		if (chest.m_wagon != null || chest.m_rootObjectOverride != null || chest.GetComponent<TombStone>() != null)
		{
			return false; // Karren, Schiffe, Gräber
		}
		if (view.IsOwner() ? chest.IsInUse() : view.GetZDO().GetInt(ZDOVars.s_inUse) == 1)
		{
			return false; // jemand hat sie offen, auch der eigene Spieler (ein anderer sagte ohnehin nein)
		}
		Piece? piece = chest.m_piece;
		if (piece == null || !piece.IsPlacedByPlayer())
		{
			return false; // nur gebaute Kisten, keine Truhen in Dungeons
		}
		bool access = chest.m_privacy switch
		{
			Container.PrivacySetting.Public => true,
			Container.PrivacySetting.Private => creator != 0L && piece.GetCreator() == creator,
			_ => false, // wie Valheims CheckAccess
		};
		return access && WardAllows(chest.transform.position, creator);
	}

	/// <summary>Jeder aktive Schutzbereich über der Kiste muss den Erbauer des Trogs zulassen (Erbauer des Bereichs oder eingetragen).</summary>
	private static bool WardAllows(Vector3 point, long creator)
	{
		foreach (PrivateArea area in PrivateArea.m_allAreas)
		{
			if (area == null || !area.IsEnabled() || !area.IsInside(point, 0f))
			{
				continue;
			}
			bool own = creator != 0L && area.m_piece != null && area.m_piece.GetCreator() == creator;
			if (!own && (creator == 0L || !area.IsPermitted(creator)))
			{
				return false;
			}
		}
		return true;
	}

	/// <summary>So viel darf von dieser Sorte aus der Kiste: alles Freie, mit KeepOneInChest bis auf ein Stück (ein fixiertes zählt als dieses).</summary>
	private static int Spare(Inventory chest, string name)
	{
		int free = 0;
		bool locked = false;
		foreach (ItemDrop.ItemData item in chest.GetAllItems())
		{
			if (item.m_shared.m_name != name)
			{
				continue;
			}
			if (Gc.IsLocked(item))
			{
				locked = true;
			}
			else
			{
				free += item.m_stack;
			}
		}
		return Troughs.KeepOne.Value && !locked ? Math.Max(0, free - 1) : free;
	}

	// ------------------------------------------------------------------ Umräumen

	/// <summary>
	/// Aus den Kisten, die uns gehören, auf die gemerkten Plätze. Valheims MoveItemToThis zieht genau die Menge ab, die ankommt
	/// (der Stapel in der Kiste wird kleiner oder verschwindet); beide Inventare speichern sich als Besitzer selbst.
	/// </summary>
	private static void Move(Trough trough, List<Container> sources)
	{
		List<Container> owned = sources.Where(chest => chest != null && Owned(chest) && Usable(chest, trough.Piece != null ? trough.Piece.GetCreator() : 0L)).ToList();
		if (owned.Count == 0)
		{
			return;
		}
		trough.Box!.Load();
		foreach (Container chest in owned)
		{
			chest.Load(); // neuester Stand nach der Übergabe
		}
		Inventory into = trough.Inventory;
		int moved = 0;
		Trough.Internal++;
		try
		{
			foreach (KeyValuePair<(int X, int Y), string> slot in trough.Slots().OrderBy(s => s.Key.Y).ThenBy(s => s.Key.X))
			{
				if (!Troughs.IsFoodPrefab(slot.Value))
				{
					continue;
				}
				foreach (Container chest in owned)
				{
					moved += Fill(into, chest.GetInventory(), slot.Key.X, slot.Key.Y, slot.Value);
				}
			}
			if (moved > 0)
			{
				// Valheims Inventory.AddItem(item, amount, x, y) meldet die Änderung nur, wenn es einen eigenen Spieler gibt: Auf dem
				// dedizierten Server speicherte sich der Trog sonst nie, das Futter wäre aus der Kiste weg und käme nirgends an.
				into.Changed();
			}
		}
		finally
		{
			Trough.Internal--;
		}
		if (moved > 0)
		{
			Troughs.Log.LogDebug($"Futtertrog nachgefüllt: {moved} Stück aus {owned.Count} Kisten.");
		}
	}

	/// <summary>Einen Platz aus einer Kiste auffüllen. Ergebnis: angekommene Stücke.</summary>
	private static int Fill(Inventory into, Inventory from, int x, int y, string prefab)
	{
		int moved = 0;
		foreach (ItemDrop.ItemData item in new List<ItemDrop.ItemData>(from.GetAllItems()))
		{
			ItemDrop.ItemData? there = into.GetItemAt(x, y);
			if (there != null && (Trough.PrefabOf(there) != prefab || !TakesMore(there)))
			{
				break;
			}
			if (Gc.IsLocked(item) || Trough.PrefabOf(item) != prefab || (there != null && !there.IsSameType(item)))
			{
				continue;
			}
			int room = there == null ? item.m_shared.m_maxStackSize : there.m_shared.m_maxStackSize - there.m_stack;
			int take = Math.Min(Math.Min(room, item.m_stack), Spare(from, item.m_shared.m_name));
			if (take <= 0)
			{
				continue;
			}
			int before = item.m_stack;
			into.MoveItemToThis(from, item, take, x, y);
			moved += before - item.m_stack; // zählen, was ankam (SDK: AddItem meldet teils false)
		}
		return moved;
	}
}

// ---------------------------------------------------------------------- Patches

/// <summary>Jeder Behälter mit ZDO kommt in die Liste, aus der Tröge ihre Kisten nehmen, und bekommt Anfrage und Antwort fürs Nachfüllen.</summary>
[HarmonyPatch(typeof(Container), nameof(Container.Awake))]
internal static class RefillChestPatch
{
	private static void Postfix(Container __instance)
	{
		try
		{
			Refill.Register(__instance);
		}
		catch (Exception e)
		{
			Feeding.Report(e);
		}
	}
}
