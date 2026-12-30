using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using GC.Shared;
using HarmonyLib;
using UnityEngine;

namespace GC.Server.Futtertrog;

/// <summary>Wer ein Futter in den Trog gelegt hat: Sitzung, Spieler-ID und Tierpflege-Stufe beim Einlegen (−1 = unbekannt).</summary>
internal struct Filler
{
	public long PlayerId;
	public long Session;
	public float Skill;

	internal static Filler Of(Player player)
	{
		long session = player.GetZDOID().UserID;
		float skill = GcHooks.GetCareSkill(session);
		return new Filler { PlayerId = player.GetPlayerID(), Session = session, Skill = skill >= 0f ? Mathf.Clamp(skill, 0f, 100f) : -1f };
	}
}

/// <summary>
/// Ein Futtertrog in der Welt. Alle geladenen Tröge stehen in <see cref="All"/>: Tiere suchen nur in dieser Liste, ohne
/// Physik-Abfragen.
///
/// Mehrspieler (Gorduan, 07.11.2026: Verdopplung durch Besitzwechsel an Kisten, siehe Kern\Features\GraveTakeAll.cs): Das Inventar
/// des Trogs ändert nur, wer sein ZDO besitzt. Ein Tier, das einem anderen Spiel gehört, fragt per RPC an (TakeRpc); der Besitzer
/// lädt den neuesten Stand, nimmt ein Stück (nur wenn es da ist und niemand den Trog offen hat) und antwortet (TookRpc) mit dem
/// Prefab und dem, der es hineinlegte. Erst bei „ja“ frisst das Tier. Kommt ein „ja“ zu spät oder gehört das Tier inzwischen
/// einem anderen, legt BackRpc das Stück zurück (beim Besitzer, notfalls neben den Trog).
///
/// Gemerkt wird im ZDO des Trogs (nur der Besitzer schreibt):
///  * gc_ft_slots: welches Futter auf welchem Platz liegt oder lag („x,y=Prefab;…“). Fressen und Nachfüllen lassen geleerte
///    Plätze stehen, damit sie mit demselben Futter nachgefüllt werden; was ein Spieler von Hand umräumt oder herausnimmt,
///    gilt sofort (der Platz ist vergessen, wenn er ihn leert).
///  * gc_ft_fill: wer jede Sorte zuletzt hineinlegte („Prefab=Spieler-ID|Sitzung|Stufe;…“), für die Tierpflege von GC_Tiere.
///    Nachgefülltes aus Kisten zählt für diesen Spieler, ohne ihn für den Erbauer des Trogs.
/// </summary>
internal sealed class Trough : MonoBehaviour
{
	internal const string TakeRpc = "GC_FeedTroughTake";
	internal const string TookRpc = "GC_FeedTroughTook";
	internal const string BackRpc = "GC_FeedTroughBack";

	private static readonly int SlotsHash = "gc_ft_slots".GetStableHashCode();
	private static readonly int FillersHash = "gc_ft_fill".GetStableHashCode();

	/// <summary>Alle geladenen Tröge (mit ZDO; die Bauvorschau zählt nicht).</summary>
	internal static readonly List<Trough> All = new();

	/// <summary>Inventar → Trog, für die Futter-Sperre und Container-Änderungen.</summary>
	internal static readonly Dictionary<Inventory, Trough> ByInventory = new();

	/// <summary>Über 0, solange die Mod selbst den Inhalt ändert (Fressen, Nachfüllen, Zurücklegen): geleerte Plätze bleiben gemerkt.</summary>
	internal static int Internal;

	internal ZNetView? View;
	internal Container? Box;
	internal Piece? Piece;

	/// <summary>Sizes.Small/Medium/Large: welche Tiere hier fressen (Server-Regel SizeMatch).</summary>
	internal int Size = Sizes.Large;
	private Collider? shape;
	private Inventory? bound;

	/// <summary>Stückzahl je Futter beim letzten bekannten Stand: Was beim Besitzer von Hand dazukommt, legte der eigene Spieler hinein.</summary>
	private Dictionary<string, int> seen = new();

	/// <summary>Nächstes Nachfüllen (Time.time) und eine laufende Anfrage an Kisten (Refill).</summary>
	internal float NextRefill;
	internal Refill.Job? Job;

	private void Awake()
	{
		View = GetComponent<ZNetView>();
		if (View == null || View.GetZDO() == null)
		{
			View = null;
			return; // Bauvorschau
		}
		Box = GetComponent<Container>();
		Piece = GetComponent<Piece>();
		Size = Sizes.OfTrough(Utils.GetPrefabName(gameObject));
		shape = FindShape();
		View.Register<int, string>(TakeRpc, RPC_Take);
		View.Register<int, string, ZPackage>(TookRpc, RPC_Took);
		View.Register<string, int, int>(BackRpc, RPC_Back);
		All.Add(this);
		Bind();
		NextRefill = Time.time + UnityEngine.Random.Range(2f, Futtertrog.Refill.Interval); // nicht alle Tröge im selben Bild
	}

	private void Start() => Bind();

	private void OnDestroy()
	{
		All.Remove(this);
		if (bound != null)
		{
			ByInventory.Remove(bound);
		}
	}

	/// <summary>Das Inventar entsteht in Container.Awake; je nach Reihenfolge der Komponenten erst danach.</summary>
	private void Bind()
	{
		if (bound == null && View != null && Box != null && Box.GetInventory() is Inventory inventory)
		{
			bound = inventory;
			ByInventory[inventory] = this;
		}
	}

	internal bool Valid => View != null && View.IsValid() && Box != null && Box.GetInventory() != null;

	/// <summary>Tiere fressen hier (Regel an, Trog in Ordnung).</summary>
	internal bool Feeds => Valid && Troughs.On;

	internal Inventory Inventory => Box!.GetInventory();

	internal Vector3 Center => shape != null ? shape.bounds.center : transform.position;

	// ------------------------------------------------------------------ Form: wo ein Tier steht

	private Collider? FindShape()
	{
		Collider? any = null;
		foreach (Collider collider in GetComponentsInChildren<Collider>(true))
		{
			if (collider.isTrigger)
			{
				continue;
			}
			if (collider is BoxCollider)
			{
				return collider;
			}
			any ??= collider;
		}
		return any;
	}

	/// <summary>Nächster Punkt des Trogs zu dieser Stelle (Kollider; ein nicht-konvexes Netz nur über seine Box).</summary>
	internal Vector3 Closest(Vector3 point)
	{
		if (shape == null)
		{
			return transform.position;
		}
		bool exact = shape is BoxCollider || shape is SphereCollider || shape is CapsuleCollider || (shape is MeshCollider mesh && mesh.convex);
		return exact ? shape.ClosestPoint(point) : shape.bounds.ClosestPoint(point);
	}

	/// <summary>Waagerechter Abstand von dieser Stelle zum Trog (0 = darin).</summary>
	internal float DistanceTo(Vector3 point) => Utils.DistanceXZ(point, Closest(point));

	/// <summary>Stehplatz eines Tiers (Radius) am Trog, auf der Seite, von der es kommt, knapp außerhalb des Kolliders.</summary>
	internal Vector3 StandPoint(Vector3 from, float radius)
	{
		Vector3 center = Center;
		Vector3 edge = Closest(from);
		Vector3 outward = edge - center;
		outward.y = 0f;
		if (outward.sqrMagnitude < 0.0001f)
		{
			outward = from - center;
			outward.y = 0f;
		}
		if (outward.sqrMagnitude < 0.0001f)
		{
			outward = transform.forward;
		}
		Vector3 stand = edge + outward.normalized * (radius + 0.3f);
		stand.y = transform.position.y;
		return stand;
	}

	// ------------------------------------------------------------------ Inhalt

	internal static string PrefabOf(ItemDrop.ItemData item)
	{
		if (item.m_dropPrefab != null)
		{
			return item.m_dropPrefab.name;
		}
		GameObject? prefab = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(item.m_shared) : null;
		return prefab != null ? prefab.name : "";
	}

	/// <summary>Stücke, die dieses Tier hier frisst (Stand dieses Spiels; fixierte Items zählen nicht).</summary>
	internal int Edible(Func<ItemDrop.ItemData, bool> eats)
	{
		int count = 0;
		if (!Valid)
		{
			return 0;
		}
		foreach (ItemDrop.ItemData item in Inventory.GetAllItems())
		{
			if (!Gc.IsLocked(item) && eats(item))
			{
				count += item.m_stack;
			}
		}
		return count;
	}

	/// <summary>Namen (m_shared.m_name) des Futters hier, das dieses Tier frisst, in der Reihenfolge der Plätze.</summary>
	internal List<string> EdibleNames(Func<ItemDrop.ItemData, bool> eats)
	{
		List<string> names = new();
		if (!Valid)
		{
			return names;
		}
		foreach (ItemDrop.ItemData item in Inventory.GetAllItemsInGridOrder())
		{
			if (!Gc.IsLocked(item) && eats(item) && !names.Contains(item.m_shared.m_name))
			{
				names.Add(item.m_shared.m_name);
			}
		}
		return names;
	}

	/// <summary>
	/// Beim Besitzer: ein Stück nehmen, das eins dieser Futter ist (Plätze der Reihe nach, fixierte nicht), wenn niemand den Trog
	/// offen hat. Ergebnis: Prefab des Stücks, leer = keins.
	/// </summary>
	internal string TakeOne(ICollection<string> names, out Filler filler)
	{
		filler = default;
		if (!Feeds || !View!.IsOwner() || Box!.IsInUse())
		{
			return "";
		}
		Box.Load(); // neuester Stand (CheckForChanges lädt nur einmal je Sekunde)
		foreach (ItemDrop.ItemData item in Inventory.GetAllItemsInGridOrder())
		{
			if (!names.Contains(item.m_shared.m_name) || Gc.IsLocked(item))
			{
				continue;
			}
			string prefab = PrefabOf(item);
			if (prefab.Length == 0)
			{
				continue;
			}
			bool removed;
			Internal++;
			try
			{
				removed = Inventory.RemoveOneItem(item); // speichert über OnContainerChanged
			}
			finally
			{
				Internal--;
			}
			if (removed)
			{
				filler = FillerOf(prefab);
				return prefab;
			}
		}
		return "";
	}

	/// <summary>
	/// Ein Stück zurück in den Trog (die Antwort kam zu spät, oder das Tier gehört nicht mehr diesem Spiel). Nur der Besitzer legt
	/// es hinein; sonst geht es an ihn weiter (höchstens zweimal), notfalls fällt es neben den Trog. Nie an „alle“ senden: Jeder
	/// legte es sonst zurück. Angenommen wird nur ein einzelnes Stück Tierfutter (Review 10.11.2026: sonst ließe ein veränderter
	/// Client beliebige Items neben einem Trog entstehen).
	/// </summary>
	internal void GiveBack(string prefab, int count, int hops)
	{
		ItemDrop? drop = Troughs.ItemPrefab(prefab);
		if (count != 1 || drop == null || !Troughs.IsFoodPrefab(prefab))
		{
			Troughs.Log.LogWarning($"Futtertrog: Zurücklegen von {count} × „{prefab}“ abgelehnt (nur ein Stück Tierfutter).");
			return;
		}
		if (!Valid)
		{
			Drop(drop, count, transform.position);
			Troughs.Log.LogInfo($"Futtertrog: {prefab} zurück, der Trog ist aber kaputt: Es liegt daneben.");
			return;
		}
		if (!View!.IsOwner())
		{
			long owner = View.GetZDO().GetOwner();
			if (owner != 0L && hops < 2)
			{
				// Hat der Besitzer den Trog nicht geladen, verwirft Valheim das RPC und das Stück ist weg: lieber verloren als doppelt
				View.InvokeRPC(owner, BackRpc, prefab, count, hops + 1);
				Troughs.Log.LogInfo($"Futtertrog: {prefab} zum Zurücklegen an den Besitzer des Trogs (Sitzung {owner}) geschickt; kommt es dort nicht an, ist es verloren.");
				return;
			}
			Drop(drop, count, Center + Vector3.up * 0.5f);
			Troughs.Log.LogInfo($"Futtertrog: {prefab} zurück, aber kein Besitzer des Trogs erreichbar: Es liegt daneben.");
			return;
		}
		Box!.Load();
		int before = CountOf(prefab);
		Internal++;
		try
		{
			ItemDrop.ItemData data = drop.m_itemData.Clone();
			data.m_dropPrefab = drop.gameObject;
			data.m_stack = count;
			data.m_worldLevel = (byte)Game.m_worldLevel;
			Inventory.AddItem(data);
		}
		finally
		{
			Internal--;
		}
		int added = CountOf(prefab) - before; // AddItem fügt teils hinzu und meldet trotzdem false (SDK)
		if (added < count)
		{
			Drop(drop, count - added, Center + Vector3.up * 0.5f);
		}
	}

	private static void Drop(ItemDrop drop, int count, Vector3 position)
	{
		ItemDrop.ItemData data = drop.m_itemData.Clone();
		data.m_dropPrefab = drop.gameObject;
		data.m_worldLevel = (byte)Game.m_worldLevel;
		ItemDrop.DropItem(data, count, position, Quaternion.identity);
	}

	private int CountOf(string prefab)
	{
		int count = 0;
		foreach (ItemDrop.ItemData item in Inventory.GetAllItems())
		{
			if (PrefabOf(item) == prefab)
			{
				count += item.m_stack;
			}
		}
		return count;
	}

	// ------------------------------------------------------------------ RPCs

	/// <summary>Anfrage eines Tier-Besitzers (beim Besitzer des Trogs): ein Stück dieser Futter (Namen mit \n getrennt).</summary>
	private void RPC_Take(long sender, int id, string names)
	{
		string prefab = "";
		Filler filler = default;
		try
		{
			prefab = TakeFor(sender, names.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries), out filler);
		}
		catch (Exception e)
		{
			Troughs.Log.LogWarning($"Futtertrog: Anfrage nicht bearbeitet: {e.Message}");
		}
		if (prefab.Length > 0 && sender != ZNet.GetUID())
		{
			granted.Add((sender, prefab, Time.time + GrantSeconds));
			// Valheim verwirft ein RPC an ein Objekt, das der Empfänger nicht geladen hat: Dann ist dieses Stück verloren (lieber
			// verloren als verdoppelt). Der Fragende meldet im Log, wenn seine Antwort ausblieb.
			Troughs.Log.LogDebug($"Futtertrog: {prefab} für ein Tier von Sitzung {sender} genommen (Anfrage {id}).");
		}
		ZPackage data = new();
		data.Write(filler.PlayerId);
		data.Write(filler.Session);
		data.Write(filler.Skill);
		View!.InvokeRPC(sender, TookRpc, id, prefab, data);
	}

	/// <summary>Antwort an den Tier-Besitzer: Prefab des genommenen Stücks (leer = nein) und wer es hineinlegte.</summary>
	private void RPC_Took(long sender, int id, string prefab, ZPackage data)
	{
		Filler filler = new() { PlayerId = data.ReadLong(), Session = data.ReadLong(), Skill = data.ReadSingle() };
		Feeding.Answer(this, id, prefab, filler);
	}

	/// <summary>
	/// Codex review 30.12.2026: only a piece this game handed to the same sender comes back, once. After a change of owner the
	/// new owner does not know it: then the piece is lost rather than duplicated.
	/// </summary>
	private void RPC_Back(long sender, string prefab, int count, int hops)
	{
		float now = Time.time;
		granted.RemoveAll(grant => grant.Until < now);
		int index = granted.FindIndex(grant => grant.Sender == sender && grant.Prefab == prefab);
		if (index < 0)
		{
			Troughs.Log.LogWarning($"Futtertrog: Zurücklegen von „{prefab}“ durch Sitzung {sender} abgelehnt (nicht hier genommen).");
			return;
		}
		granted.RemoveAt(index);
		GiveBack(prefab, count, Math.Max(0, hops));
	}

	private const float GrantSeconds = 60f; // as long as Feeding remembers its own requests
	private const float GrantReach = 10f; // eating distance plus size plus network delay

	private readonly List<(long Sender, string Prefab, float Until)> granted = new();

	private const float ServeSeconds = 20f; // one piece per animal and time, as long as an animal avoids a trough after a failed try

	private static readonly Dictionary<ZDOID, float> ServedUntil = new();

	/// <summary>
	/// Codex review 30.12.2026: food is only for a hungry animal at this trough (tame, or wild and being tamed) that belongs to
	/// the asking game, only what that animal eats, and one piece at a time.
	/// </summary>
	private string TakeFor(long sender, string[] names, out Filler filler)
	{
		filler = default;
		float now = Time.time;
		foreach (Character animal in Character.GetAllCharacters())
		{
			if (animal == null || animal.IsDead() || animal.m_nview == null || !animal.m_nview.IsValid() || animal.m_nview.GetZDO().GetOwner() != sender
				|| DistanceTo(animal.transform.position) > GrantReach)
			{
				continue;
			}
			ZDOID id = animal.m_nview.GetZDO().m_uid;
			Tameable? tame = animal.GetComponent<Tameable>();
			if (tame == null || !tame.IsHungry() || (ServedUntil.TryGetValue(id, out float until) && now < until))
			{
				continue;
			}
			List<string> eaten = EdibleNames(Feeding.Diet(animal)).Where(names.Contains).ToList();
			string prefab = eaten.Count > 0 ? TakeOne(eaten, out filler) : "";
			if (prefab.Length > 0)
			{
				foreach (ZDOID old in ServedUntil.Where(entry => entry.Value < now).Select(entry => entry.Key).ToList())
				{
					ServedUntil.Remove(old);
				}
				ServedUntil[id] = now + ServeSeconds;
				return prefab;
			}
		}
		return "";
	}

	/// <summary>Ist dieser Behälter ein Futtertrog? (GcHooks.IsFeedTrough, VPlus)</summary>
	internal static bool Is(Container? container) => container != null && container.GetComponent<Trough>() != null;

	// ------------------------------------------------------------------ Gemerktes im ZDO

	/// <summary>Gemerkte Plätze: (x, y) → Prefab des Futters.</summary>
	internal Dictionary<(int X, int Y), string> Slots()
	{
		Dictionary<(int X, int Y), string> slots = new();
		string text = View != null && View.IsValid() ? View.GetZDO().GetString(SlotsHash, "") : "";
		foreach (string part in text.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
		{
			int equals = part.IndexOf('=');
			string[] pos = equals > 0 ? part.Substring(0, equals).Split(',') : Array.Empty<string>();
			if (pos.Length == 2 && int.TryParse(pos[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
				&& int.TryParse(pos[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y))
			{
				slots[(x, y)] = part.Substring(equals + 1);
			}
		}
		return slots;
	}

	private static string WriteSlots(Dictionary<(int X, int Y), string> slots)
	{
		StringBuilder sb = new();
		foreach (KeyValuePair<(int X, int Y), string> slot in slots.OrderBy(s => s.Key.Y).ThenBy(s => s.Key.X))
		{
			sb.Append(sb.Length > 0 ? ";" : "").Append(slot.Key.X.ToString(CultureInfo.InvariantCulture)).Append(',')
				.Append(slot.Key.Y.ToString(CultureInfo.InvariantCulture)).Append('=').Append(slot.Value);
		}
		return sb.ToString();
	}

	private Dictionary<string, Filler> Fillers()
	{
		Dictionary<string, Filler> fillers = new();
		string text = View != null && View.IsValid() ? View.GetZDO().GetString(FillersHash, "") : "";
		foreach (string part in text.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
		{
			int equals = part.IndexOf('=');
			string[] values = equals > 0 ? part.Substring(equals + 1).Split('|') : Array.Empty<string>();
			if (values.Length == 3 && long.TryParse(values[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long id)
				&& long.TryParse(values[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long session)
				&& float.TryParse(values[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float skill))
			{
				fillers[part.Substring(0, equals)] = new Filler { PlayerId = id, Session = session, Skill = skill };
			}
		}
		return fillers;
	}

	private static string WriteFillers(Dictionary<string, Filler> fillers)
	{
		StringBuilder sb = new();
		foreach (KeyValuePair<string, Filler> entry in fillers.OrderBy(f => f.Key, StringComparer.Ordinal))
		{
			sb.Append(sb.Length > 0 ? ";" : "").Append(entry.Key).Append('=')
				.Append(entry.Value.PlayerId.ToString(CultureInfo.InvariantCulture)).Append('|')
				.Append(entry.Value.Session.ToString(CultureInfo.InvariantCulture)).Append('|')
				.Append(entry.Value.Skill.ToString("0.##", CultureInfo.InvariantCulture));
		}
		return sb.ToString();
	}

	/// <summary>Wer diese Sorte hineinlegte; ohne Eintrag der Erbauer des Trogs (Sitzung sucht GC_Tiere über die Spieler-ID).</summary>
	private Filler FillerOf(string prefab)
	{
		if (Fillers().TryGetValue(prefab, out Filler filler))
		{
			return filler;
		}
		return new Filler { PlayerId = Piece != null ? Piece.GetCreator() : 0L, Session = 0L, Skill = -1f };
	}

	/// <summary>
	/// Nach jeder Änderung des Inventars (Container.OnContainerChanged). Beim Laden aus den Weltdaten nur den Stand merken. Beim
	/// Besitzer: gemerkte Plätze nachführen (eigene Änderungen behalten geleerte Plätze, Änderungen von Hand ersetzen sie), und
	/// Futter, das von Hand dazukam, dem eigenen Spieler zuschreiben.
	/// </summary>
	internal void Changed()
	{
		if (!Valid)
		{
			return;
		}
		Dictionary<string, int> now = new();
		foreach (ItemDrop.ItemData item in Inventory.GetAllItems())
		{
			string prefab = PrefabOf(item);
			now.TryGetValue(prefab, out int count);
			now[prefab] = count + item.m_stack;
		}
		if (!Box!.m_loading && View!.IsOwner() && Troughs.On)
		{
			Remember(now);
		}
		seen = now;
	}

	private void Remember(Dictionary<string, int> now)
	{
		ZDO zdo = View!.GetZDO();
		bool manual = Internal == 0;
		Dictionary<(int X, int Y), string> before = Slots();
		Dictionary<(int X, int Y), string> slots = manual ? new() : new(before);
		foreach (ItemDrop.ItemData item in Inventory.GetAllItems())
		{
			string prefab = PrefabOf(item);
			if (prefab.Length > 0 && Troughs.IsFood(item))
			{
				slots[(item.m_gridPos.x, item.m_gridPos.y)] = prefab;
			}
		}
		bool written = false;
		string slotText = WriteSlots(slots);
		if (slotText != WriteSlots(before))
		{
			zdo.Set(SlotsHash, slotText);
			written = true;
		}
		Player? player = Player.m_localPlayer;
		if (manual && player != null)
		{
			Dictionary<string, Filler> fillers = Fillers();
			bool changed = false;
			foreach (KeyValuePair<string, int> entry in now)
			{
				seen.TryGetValue(entry.Key, out int had);
				if (entry.Value > had && entry.Key.Length > 0 && Troughs.IsFoodPrefab(entry.Key))
				{
					fillers[entry.Key] = Filler.Of(player);
					changed = true;
				}
			}
			if (changed)
			{
				zdo.Set(FillersHash, WriteFillers(fillers));
				written = true;
			}
		}
		if (written)
		{
			// Unser Inventar ist der gespeicherte Stand; ohne das lüde CheckForChanges es wegen der neuen DataRevision neu
			Box!.m_lastRevision = zdo.DataRevision;
		}
	}
}

/// <summary>Inhalt eines Trogs geändert (von Hand, durch Tiere, Nachfüllen oder beim Laden): Plätze und Fütterer nachführen.</summary>
[HarmonyPatch(typeof(Container), nameof(Container.OnContainerChanged))]
internal static class TroughChangedPatch
{
	private static void Postfix(Container __instance)
	{
		Inventory? inventory = __instance.m_inventory;
		if (inventory == null || Trough.ByInventory.Count == 0 || !Trough.ByInventory.TryGetValue(inventory, out Trough trough))
		{
			return;
		}
		try
		{
			trough.Changed();
		}
		catch (Exception e)
		{
			Feeding.Report(e);
		}
	}
}
