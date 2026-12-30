using System;
using System.Collections.Generic;
using GC.Shared;
using HarmonyLib;
using UnityEngine;

namespace GC.Server.Futtertrog;

/// <summary>
/// Tiere fressen aus Futtertrögen (Gorduan, 10.11.2026), zahm oder wild, wie Futter vom Boden.
///
/// Valheim (MonsterAI.UpdateConsumeItem, 1.0.20): Ein hungriges Tier (Tameable.IsHungry) sucht alle 10 s
/// (m_consumeSearchInterval) das nächste Futter am Boden im Umkreis m_consumeSearchRange (FindClosestConsumableItem, mit Weg),
/// läuft bis m_consumeRange hin, schaut es an, nimmt ein Stück (ItemDrop.RemoveOne) und meldet es über m_onConsumedItem
/// (Tameable.OnConsumedItem: satt, Zähmen läuft weiter; GC_Tierarten: Zähmbonus des Futters, Unbjørn-Fleisch; GC_Futterfolge:
/// Warten vorbei; GC_Tiere: Fütterer). Im Kampf, geritten oder schlafend frisst es nicht. Procreation fragt nur IsHungry.
///
/// Hier: Findet Valheims Suche (oder die von GC_Futterfolge) kein Futter am Boden, sucht das Tier den nächsten Trog in der
/// Liste aller Tröge (keine Physik-Abfrage), der etwas enthält, das es frisst: im Umkreis Suchradius × SearchFactor × Reichweite
/// von GC_Futterfolge (GcHooks.FeedRangeFactor), an seiner Leine erreichbar (GC_Tiere), mit Weg zu einem Stehplatz am Trog
/// (höchstens zwei neue Wegprüfungen je Suche, Ergebnisse gelten 20 s). Mit GC_Futterfolge gilt dessen Reihenfolge auch am
/// Trog (GcHooks.FeedTurn), ohne die Mod der nächste Trog zuerst. Nur Tiere mit Tameable (Hunger), wie bei Valheim.
/// Am Trog fragt der Besitzer des Tiers den Besitzer des Trogs nach einem Stück (Trough, TakeRpc); gehören beide demselben
/// Spiel, nimmt es direkt. Erst bei „ja“ frisst es, mit allem, was Valheim beim Fressen tut: m_onConsumedItem mit dem
/// ItemDrop der Vorlage (alle Empfänger lesen nur m_itemData.m_shared, geprüft: Valheims Tameable, GC_Tierarten, GC_Futterfolge;
/// GC_Tiere erkennt sein Futter am Boden an der Instanz und überspringt es), Fress-Effekt und -Animation. Den Fütterer bekommt
/// GC_Tiere über GcHooks.TroughFed (wer das Futter hineinlegte). Antwortet niemand in 4 s, gibt das Tier auf; ein späteres
/// „ja“ legt das Stück zurück.
///
/// Hirsch, Hase, Robbe (einfache Tier-KI, mit GC_Tierarten zähmbar): GC_Tierarten lässt sie hungrig Futter am Boden suchen
/// (Graze, 10 m). Haben sie dort keins (GcHooks.GrazeTarget), gehen sie wie oben an einen Trog, alle 4 s gesucht.
/// </summary>
internal static class Feeding
{
	/// <summary>So lange darf der Weg zum Trog dauern.</summary>
	private const float VisitSeconds = 30f;

	/// <summary>So lange wartet das Tier auf die Antwort des Trog-Besitzers.</summary>
	private const float AnswerSeconds = 4f;

	/// <summary>Abgelehnt, leer oder kein Weg: so lange meidet das Tier diesen Trog.</summary>
	private const float BlockSeconds = 20f;

	/// <summary>So lange gilt eine Wegprüfung (Tier → Trog).</summary>
	private const float PathMemory = 20f;

	/// <summary>Neue Wegprüfungen je Suche.</summary>
	private const int FreshPathChecks = 2;

	/// <summary>Einfache Tier-KI: so oft sucht ein hungriges Tier einen Trog; so weit wie GC_Tierarten am Boden (Graze).</summary>
	private const float GrazeSearchSeconds = 4f;
	private const float GrazeRange = 10f;
	private const float GrazeEatRange = 1.2f;

	/// <summary>Monster-KI dreht sich zum Trog wie Valheim zum Futter (20°); dreht es sich nicht, frisst es nach dieser Zeit trotzdem.</summary>
	private const float LookSeconds = 3f;

	/// <summary>So lange gilt eine gestellte Anfrage als offen: Nur auf eigene, offene Anfragen wird eine Antwort angenommen.</summary>
	private const float AnswerMemory = 60f;

	private sealed class Visit
	{
		public Trough Trough = null!;
		public Vector3 Stand;
		public float Since;
		public float Arrived;
		public int Request;
		public float Asked;

		/// <summary>Was das Tier frisst; einmal beim Suchen angelegt (Review 10.11.2026: nicht in jedem Bild neu).</summary>
		public Func<ItemDrop.ItemData, bool> Eats = null!;
	}

	private sealed class Pending
	{
		public BaseAI? Ai;
		public Trough? Trough;
		public float Until;
	}

	private static readonly Dictionary<BaseAI, Visit> Visits = new();
	private static readonly Dictionary<int, Pending> Requests = new();

	/// <summary>Gestellte Anfragen, auf die noch keine Antwort kam (ID → bis wann sie gilt), auch die, auf die kein Tier mehr wartet.</summary>
	private static readonly Dictionary<int, float> Outstanding = new();
	private static readonly Dictionary<long, float> Blocked = new();
	private static readonly Dictionary<long, KeyValuePair<bool, float>> Paths = new();
	private static readonly Dictionary<BaseAI, float> NextGraze = new();
	private static int lastRequest;
	private static float nextCleanup;
	private static bool reported;
	private static EffectList? grazeEffects;

	// Schlüssel von GC_Tiere am Tier (ohne GC_Tiere nie gesetzt), wie in GC_Futterfolge
	private static readonly int HolderHash = GcKeys.LeashHolder.GetStableHashCode();
	private static readonly int TiedHash = GcKeys.LeashTied.GetStableHashCode();
	private static readonly int PostHash = GcKeys.LeashPost.GetStableHashCode();
	private static readonly int MaxLengthHash = GcKeys.LeashMax.GetStableHashCode();
	private const float DefaultLeashLength = 10f;

	// ------------------------------------------------------------------ Monster-KI (Wolf, Wildschwein, Lox, Huhn, Bär, Nixe …)

	/// <summary>Nach Valheims Futtersuche ohne Fund (auch der von GC_Futterfolge): einen Trog suchen.</summary>
	internal static void AfterSearch(MonsterAI ai, float maxRange)
	{
		if (Trough.All.Count == 0 || !Troughs.On || Visits.ContainsKey(ai) || ai.m_character == null || ai.m_tamable == null || !ai.m_tamable.IsHungry())
		{
			return;
		}
		float range = maxRange * Troughs.SearchFactor.Value * GcHooks.GetFeedRangeFactor(ai);
		Seek(ai, Eats(ai), range, ai.m_consumeRange);
	}

	/// <summary>Vor Valheims UpdateConsumeItem: Ist das Tier auf dem Weg zum Trog? true = die Mod führt es, Valheims Teil entfällt.</summary>
	internal static bool Update(MonsterAI ai, float dt)
	{
		if (!Visits.TryGetValue(ai, out Visit visit))
		{
			return false;
		}
		if (ai.m_consumeTarget != null && visit.Request == 0)
		{
			End(ai, visit, false); // Futter am Boden geht vor
			return false;
		}
		return Step(ai, visit, dt, ai.m_consumeRange);
	}

	// ------------------------------------------------------------------ Einfache Tier-KI (Hirsch, Hase, Robbe mit GC_Tierarten)

	/// <summary>Nach Valheims AnimalAI.UpdateAI und GC_Tierarten (Graze): hungrig, ohne Futter am Boden → Trog.</summary>
	internal static void Graze(AnimalAI ai, float dt)
	{
		bool visiting = Visits.TryGetValue(ai, out Visit visit);
		if (!visiting && Trough.All.Count == 0)
		{
			return;
		}
		Character? animal = ai.m_character;
		ICollection<string>? foods = animal != null && Troughs.On ? GcHooks.GetGrazeFoods(animal) : null;
		if (foods == null || ai.IsAlerted() || GcHooks.HasGrazeTarget(ai))
		{
			if (visiting && visit.Request == 0)
			{
				End(ai, visit, false); // Gefahr, Futter am Boden oder die Art frisst gerade nicht selbst
			}
			if (!visiting || visit.Request == 0)
			{
				return;
			}
		}
		if (visiting)
		{
			Step(ai, visit, dt, GrazeEatRange);
			return;
		}
		Tameable? tame = ai.m_tamable;
		if (tame == null || !tame.IsHungry())
		{
			return;
		}
		float now = Time.time;
		if (NextGraze.TryGetValue(ai, out float next) && now < next)
		{
			return;
		}
		NextGraze[ai] = now + GrazeSearchSeconds;
		Seek(ai, Eats(foods), GrazeRange * Troughs.SearchFactor.Value, GrazeEatRange);
	}

	// Eigene Methoden statt Lambdas in Update und Graze: Erfasste Variablen legt C# beim Betreten der Methode an, also in jedem
	// Bild für jedes Tier, auch ohne Trog. Angelegt wird nur beim Suchen; der Besuch merkt sich das Ergebnis (Visit.Eats).
	private static Func<ItemDrop.ItemData, bool> Eats(ICollection<string>? foods) => item => foods != null && foods.Contains(item.m_shared.m_name);

	private static Func<ItemDrop.ItemData, bool> Eats(MonsterAI ai) => item => ai.CanConsume(item);

	/// <summary>What this animal eats, for the owner of the trough (Trough.TakeFor).</summary>
	internal static Func<ItemDrop.ItemData, bool> Diet(Character animal) =>
		animal.GetComponent<MonsterAI>() is MonsterAI ai && ai != null ? Eats(ai) : Eats(GcHooks.GetGrazeFoods(animal));

	// ------------------------------------------------------------------ Suchen, hingehen, fragen

	/// <summary>Nächster Trog mit Futter für dieses Tier, im Umkreis, an der Leine erreichbar, mit Weg (und Vortritt mit GC_Futterfolge).</summary>
	private static void Seek(BaseAI ai, Func<ItemDrop.ItemData, bool> eats, float range, float eatRange)
	{
		Character animal = ai.m_character;
		Vector3 from = animal.transform.position;
		Reach reach = ReachOf(animal, eatRange);
		int size = Troughs.SizeMatch.Value ? Sizes.OfAnimal(animal) : -1; // −1: Regel aus, jeder Trog
		List<KeyValuePair<Trough, float>> near = new();
		foreach (Trough trough in Trough.All)
		{
			if (trough == null || !trough.Feeds || IsBlocked(ai, trough) || (size >= 0 && trough.Size > size))
			{
				continue; // Sizes: Trog der eigenen Größe oder kleiner (Gorduan, 13.11.2026)
			}
			float distance = trough.DistanceTo(from);
			if (distance <= range && reach.Covers(trough.Closest(reach.Center ?? from)))
			{
				near.Add(new KeyValuePair<Trough, float>(trough, distance));
			}
		}
		if (near.Count == 0)
		{
			return;
		}
		near.Sort((a, b) => a.Value.CompareTo(b.Value));
		int fresh = 0;
		foreach (KeyValuePair<Trough, float> entry in near)
		{
			Trough trough = entry.Key;
			int pieces = trough.Edible(eats);
			if (pieces <= 0)
			{
				continue;
			}
			if (ai is MonsterAI monster && !GcHooks.MayFeedAt(monster, trough.Center, pieces))
			{
				continue; // GC_Futterfolge: ranghöhere Tiere zuerst
			}
			Vector3 stand = trough.StandPoint(from, animal.GetRadius());
			long key = Key(ai, trough);
			bool ok;
			if (Paths.TryGetValue(key, out KeyValuePair<bool, float> known) && known.Value > Time.time)
			{
				ok = known.Key;
			}
			else
			{
				if (fresh >= FreshPathChecks)
				{
					continue;
				}
				fresh++;
				ok = ai.HavePath(stand);
				Paths[key] = new KeyValuePair<bool, float>(ok, Time.time + PathMemory);
			}
			if (ok)
			{
				Visits[ai] = new Visit { Trough = trough, Stand = stand, Since = Time.time, Eats = eats };
				return;
			}
		}
	}

	/// <summary>Ein Schritt auf dem Weg zum Trog. false: der Besuch ist vorbei, Valheims Verhalten übernimmt.</summary>
	private static bool Step(BaseAI ai, Visit visit, float dt, float eatRange)
	{
		float now = Time.time;
		Trough trough = visit.Trough;
		if (visit.Request != 0)
		{
			if (now - visit.Asked > AnswerSeconds)
			{
				End(ai, visit, true); // keine Antwort: ein späteres „ja“ legt das Stück zurück (Answer)
				Troughs.Log.LogInfo($"Futtertrog: Der Besitzer des Trogs antwortete nicht in {AnswerSeconds:0} s (Anfrage {visit.Request}), das Tier gibt auf.");
				return false;
			}
			ai.StopMoving();
			if (trough != null)
			{
				ai.LookAt(trough.Center);
			}
			return true;
		}
		Character? animal = ai.m_character;
		Tameable? tame = ai.m_tamable;
		if (animal == null || tame == null || trough == null || !trough.Feeds || animal.IsDead() || !tame.IsHungry())
		{
			End(ai, visit, false);
			return false;
		}
		if (now - visit.Since > VisitSeconds)
		{
			End(ai, visit, true);
			return false;
		}
		if (!ai.MoveTo(dt, visit.Stand, 1f, false))
		{
			return true;
		}
		// Angekommen. Valheims MoveTo meldet das auch ohne Weg: darum den Abstand zum Trog selbst prüfen
		if (trough.DistanceTo(animal.transform.position) > Mathf.Max(eatRange, 1f) + animal.GetRadius() + 0.5f)
		{
			End(ai, visit, true);
			return false;
		}
		Vector3 center = trough.Center;
		ai.LookAt(center);
		if (visit.Arrived <= 0f)
		{
			visit.Arrived = now;
		}
		if (ai is MonsterAI && !ai.IsLookingAt(center, 20f) && now - visit.Arrived < LookSeconds)
		{
			return true;
		}
		List<string> names = trough.EdibleNames(visit.Eats);
		if (names.Count == 0)
		{
			End(ai, visit, true); // inzwischen leer
			return false;
		}
		return Ask(ai, visit, names);
	}

	/// <summary>
	/// Ein Stück erbitten: Gehört der Trog diesem Spiel, direkt; sonst beim Besitzer anfragen (nie an „alle“: ohne Besitzer
	/// keine Anfrage). true: das Tier wartet auf die Antwort.
	/// </summary>
	private static bool Ask(BaseAI ai, Visit visit, List<string> names)
	{
		Trough trough = visit.Trough;
		ZNetView view = trough.View!;
		if (view.IsOwner())
		{
			string prefab = trough.TakeOne(names, out Filler filler);
			End(ai, visit, prefab.Length == 0);
			if (prefab.Length > 0)
			{
				Eat(ai, prefab, filler);
			}
			return false;
		}
		long owner = view.GetZDO().GetOwner();
		if (owner == 0L)
		{
			End(ai, visit, true);
			return false;
		}
		int id = ++lastRequest;
		if (id == 0)
		{
			id = ++lastRequest;
		}
		visit.Request = id;
		visit.Asked = Time.time;
		Requests[id] = new Pending { Ai = ai, Trough = trough, Until = Time.time + AnswerSeconds };
		Outstanding[id] = Time.time + AnswerMemory;
		ai.StopMoving();
		view.InvokeRPC(owner, Trough.TakeRpc, id, string.Join("\n", names.ToArray()));
		return true;
	}

	/// <summary>
	/// Antwort des Trog-Besitzers (TookRpc). Mit Stück: das wartende Tier frisst es; wartet keins mehr (zu spät, das Tier gehört
	/// nicht mehr diesem Spiel oder ist tot), kommt es zurück in den Trog. Nichts verdoppelt sich. Angenommen werden nur Antworten
	/// auf eigene, offene Anfragen und nur Tierfutter (Review 10.11.2026: sonst ließe ein veränderter Client Items entstehen).
	/// </summary>
	internal static void Answer(Trough trough, int id, string prefab, Filler filler)
	{
		if (!Outstanding.Remove(id))
		{
			Troughs.Log.LogWarning($"Futtertrog: Antwort auf eine unbekannte Anfrage ({id}, „{prefab}“) verworfen.");
			return;
		}
		BaseAI? ai = null;
		if (Requests.TryGetValue(id, out Pending pending))
		{
			Requests.Remove(id);
			ai = pending.Trough == trough ? pending.Ai : null;
		}
		if (prefab.Length > 0 && !Troughs.IsFoodPrefab(prefab))
		{
			Troughs.Log.LogWarning($"Futtertrog: Antwort mit „{prefab}“ (kein Tierfutter) verworfen.");
			prefab = "";
		}
		Visit? visit = null;
		if (ai != null && Visits.TryGetValue(ai, out Visit found) && found.Request == id)
		{
			visit = found;
		}
		if (prefab.Length == 0)
		{
			if (visit != null)
			{
				End(ai!, visit, true); // leer, offen oder nicht mehr dessen Trog: eine Weile meiden
			}
			return;
		}
		if (visit != null)
		{
			End(ai!, visit, false);
			if (CanEat(ai!))
			{
				Eat(ai!, prefab, filler);
				return;
			}
		}
		trough.GiveBack(prefab, 1, 0);
		Troughs.Log.LogInfo($"Futtertrog: {prefab} kam zu spät an (Tier weg oder nicht mehr hier), es liegt wieder im Trog.");
	}

	private static bool CanEat(BaseAI ai)
	{
		Character? animal = ai != null ? ai.m_character : null;
		ZNetView? view = animal != null ? animal.m_nview : null;
		return animal != null && !animal.IsDead() && view != null && view.IsValid() && view.IsOwner() && ai!.m_tamable != null;
	}

	/// <summary>Fressen wie in Valheim (beim Besitzer des Tiers), dazu der Fütterer für GC_Tiere.</summary>
	private static void Eat(BaseAI ai, string prefab, Filler filler)
	{
		ItemDrop? food = Troughs.ItemPrefab(prefab);
		Character animal = ai.m_character;
		Tameable tame = ai.m_tamable;
		if (food == null)
		{
			Troughs.Log.LogWarning($"Futtertrog: {prefab} gibt es nicht, das Tier frisst nichts.");
			return;
		}
		if (ai is MonsterAI monster)
		{
			Notify(monster.m_onConsumedItem, food);
			if (animal is Humanoid humanoid)
			{
				humanoid.m_consumeItemEffects.Create(animal.transform.position, Quaternion.identity);
			}
			if (monster.m_animator != null)
			{
				monster.m_animator.SetTrigger("consume");
			}
		}
		else
		{
			tame.OnConsumedItem(food); // wie GC_Tierarten beim Fressen vom Boden (Graze)
			GrazeEffects()?.Create(animal.transform.position, Quaternion.identity);
		}
		GcHooks.CreditTroughFeeder(tame, filler.Session, filler.PlayerId, filler.Skill);
	}

	/// <summary>Jeden Empfänger für sich: Wirft einer (eine fremde Mod, die mehr erwartet), bekommen die übrigen es trotzdem.</summary>
	private static void Notify(Action<ItemDrop>? listeners, ItemDrop food)
	{
		if (listeners == null)
		{
			return;
		}
		foreach (Delegate listener in listeners.GetInvocationList())
		{
			try
			{
				((Action<ItemDrop>)listener)(food);
			}
			catch (Exception e)
			{
				Report(e);
			}
		}
	}

	/// <summary>Fress-Effekt für Tiere ohne Humanoid (wie GC_Tierarten: der des Lox).</summary>
	private static EffectList? GrazeEffects()
	{
		if (grazeEffects == null && ZNetScene.instance != null)
		{
			GameObject? lox = ZNetScene.instance.GetPrefab("Lox");
			Humanoid? humanoid = lox != null ? lox.GetComponent<Humanoid>() : null;
			grazeEffects = humanoid != null ? humanoid.m_consumeItemEffects : new EffectList();
		}
		return grazeEffects;
	}

	private static void End(BaseAI ai, Visit visit, bool block)
	{
		Visits.Remove(ai);
		if (visit.Request != 0)
		{
			Requests.Remove(visit.Request);
		}
		if (block && visit.Trough != null)
		{
			Blocked[Key(ai, visit.Trough)] = Time.time + BlockSeconds;
		}
	}

	/// <summary>Nach einem Fehler: Besuch vergessen, Valheim führt das Tier wieder.</summary>
	internal static void Forget(BaseAI ai)
	{
		if (Visits.TryGetValue(ai, out Visit visit))
		{
			End(ai, visit, true);
		}
	}

	private static long Key(BaseAI ai, Trough trough) => ((long)ai.GetInstanceID() << 32) ^ (uint)trough.GetInstanceID();

	private static bool IsBlocked(BaseAI ai, Trough trough) => Blocked.TryGetValue(Key(ai, trough), out float until) && until > Time.time;

	// ------------------------------------------------------------------ Leine (GC_Tiere), wie GC_Futterfolge

	/// <summary>Wohin ein Tier an der Leine kommt: am Pfosten um den Pfosten, in der Hand um den Halter; ohne Leine überallhin.</summary>
	private readonly struct Reach
	{
		private readonly float radius;

		public Reach(Vector3 center, float radius)
		{
			Center = center;
			this.radius = radius;
		}

		public Vector3? Center { get; }

		public bool Covers(Vector3 point) => Center == null || (point - Center.Value).sqrMagnitude <= radius * radius;
	}

	private static Reach ReachOf(Character animal, float eatRange)
	{
		ZNetView? view = animal.m_nview;
		if (view == null || !view.IsValid())
		{
			return default;
		}
		ZDO zdo = view.GetZDO();
		float length = zdo.GetFloat(MaxLengthHash, 0f);
		if (length <= 0f)
		{
			length = DefaultLeashLength;
		}
		if (zdo.GetInt(TiedHash, 0) == 1)
		{
			return new Reach(zdo.GetVec3(PostHash, animal.transform.position), length + eatRange);
		}
		long holder = zdo.GetLong(HolderHash, 0L);
		if (holder != 0L)
		{
			Player? player = null;
			foreach (Player candidate in Player.GetAllPlayers())
			{
				if (candidate != null && candidate.GetZDOID().UserID == holder)
				{
					player = candidate;
					break;
				}
			}
			return new Reach(player != null ? player.transform.position : animal.transform.position, length + eatRange);
		}
		return default;
	}

	// ------------------------------------------------------------------ Takt und Fehler

	/// <summary>Alle 5 s: Einträge vergessener Tiere, alter Anfragen, Sperren und Wegprüfungen löschen.</summary>
	internal static void Tick()
	{
		float now = Time.time;
		if (now < nextCleanup)
		{
			return;
		}
		nextCleanup = now + 5f;
		List<BaseAI> gone = new();
		foreach (KeyValuePair<BaseAI, Visit> entry in Visits)
		{
			if (entry.Key == null || entry.Value.Trough == null || now - entry.Value.Since > 4f * VisitSeconds)
			{
				gone.Add(entry.Key!);
			}
		}
		foreach (BaseAI ai in gone)
		{
			Visits.Remove(ai);
		}
		gone.Clear();
		foreach (KeyValuePair<BaseAI, float> entry in NextGraze)
		{
			if (entry.Key == null || entry.Value < now)
			{
				gone.Add(entry.Key!);
			}
		}
		foreach (BaseAI ai in gone)
		{
			NextGraze.Remove(ai);
		}
		List<int> old = new();
		foreach (KeyValuePair<int, Pending> entry in Requests)
		{
			if (entry.Value.Until + AnswerSeconds < now)
			{
				old.Add(entry.Key); // ein noch späteres „ja“ legt das Stück zurück (Answer)
			}
		}
		foreach (int id in old)
		{
			Requests.Remove(id);
		}
		old.Clear();
		foreach (KeyValuePair<int, float> entry in Outstanding)
		{
			if (entry.Value < now)
			{
				old.Add(entry.Key);
			}
		}
		foreach (int id in old)
		{
			Outstanding.Remove(id);
			// Lieber verloren als verdoppelt: Nahm der Besitzer ein Stück und ging die Antwort unterwegs verloren (Valheim verwirft
			// RPCs an Objekte, die der Empfänger nicht geladen hat), ist dieses Stück weg.
			Troughs.Log.LogWarning($"Futtertrog: Auf Anfrage {id} kam nie eine Antwort. Hatte der Besitzer des Trogs schon ein Stück genommen, ist es verloren.");
		}
		List<long> expired = new();
		foreach (KeyValuePair<long, float> entry in Blocked)
		{
			if (entry.Value <= now)
			{
				expired.Add(entry.Key);
			}
		}
		foreach (KeyValuePair<long, KeyValuePair<bool, float>> entry in Paths)
		{
			if (entry.Value.Value <= now)
			{
				expired.Add(entry.Key);
			}
		}
		foreach (long key in expired)
		{
			Blocked.Remove(key);
			Paths.Remove(key);
		}
	}

	internal static void Report(Exception e)
	{
		if (!reported)
		{
			reported = true;
			Troughs.Log.LogWarning($"Futtertrog: {e}");
		}
	}
}

// ---------------------------------------------------------------------- Patches

/// <summary>Kein Futter am Boden gefunden (Valheim oder GC_Futterfolge): einen Trog suchen.</summary>
[HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.FindClosestConsumableItem))]
internal static class TroughSearchPatch
{
	private static void Postfix(MonsterAI __instance, float maxRange, ItemDrop? __result)
	{
		if (__result != null)
		{
			return;
		}
		try
		{
			Feeding.AfterSearch(__instance, maxRange);
		}
		catch (Exception e)
		{
			Feeding.Report(e);
		}
	}
}

/// <summary>
/// Auf dem Weg zum Trog führt die Mod das Tier (nach GC_Tierarten, das vorher die Futterliste der Art setzt). Hat ein früherer
/// Patch das Fressen gerade ausgesetzt (GC_Tiere: Befehl „hingehen“, Gehorsam an der Leine), geht das Tier auch nicht zum Trog.
/// </summary>
[HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.UpdateConsumeItem))]
[HarmonyAfter("gorduan.gc.tierarten", "gorduan.gc.tiere")]
internal static class TroughVisitPatch
{
	[HarmonyPriority(Priority.Low)]
	private static bool Prefix(MonsterAI __instance, float dt, ref bool __result, bool __runOriginal)
	{
		if (!__runOriginal)
		{
			return false;
		}
		try
		{
			if (Feeding.Update(__instance, dt))
			{
				__result = true; // beschäftigt wie mit Futter am Boden
				return false;
			}
		}
		catch (Exception e)
		{
			Feeding.Report(e);
			Feeding.Forget(__instance);
		}
		return true;
	}
}

/// <summary>Hirsch, Hase, Robbe: nach GC_Tierarten (Graze), wenn es kein Futter am Boden hat.</summary>
[HarmonyPatch(typeof(AnimalAI), nameof(AnimalAI.UpdateAI))]
[HarmonyAfter("gorduan.gc.tierarten")]
internal static class TroughGrazePatch
{
	private static void Postfix(AnimalAI __instance, float dt, bool __result)
	{
		if (!__result)
		{
			return;
		}
		try
		{
			Feeding.Graze(__instance, dt);
		}
		catch (Exception e)
		{
			Feeding.Report(e);
			Feeding.Forget(__instance);
		}
	}
}
