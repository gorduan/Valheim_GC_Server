using System;
using System.Collections.Generic;
using GC.Shared;
using HarmonyLib;
using UnityEngine;

namespace GC.Server.Souls;

/// <summary>
/// Einfangen, Beschwören und Zurückholen (Gorduan, 07.11.2026). Mit dem Stein in der Hand:
///  * Linksklick auf ein gezähmtes Tier (bis CaptureRange): Ein leerer Stein bindet sich für immer an dieses Tier und nimmt es
///    auf; ein Stein, dessen Tier draußen ist, holt es zurück. Ein gebundener Stein nimmt nur sein Tier (Gorduan: „hat man einen Stein
///    einmal an ein Tier gebunden, funktioniert es nur noch mit diesem Tier“), und ein Tier gehört nur zu einem Stein.
///  * Linksklick mit Tier im Stein: Es erscheint dort, wohin du schaust (bis SummonRange). Zeigst du auf einen Gegner, erscheint
///    es neben ihm und greift ihn gleich an (Gorduan); sonst folgt es dir.
///  * Rechtsklick: Das Tier des Steins kommt aus bis zu RecallRange zurück, auch ohne es anzusehen (Gorduan: „nah und fern“).
/// Im Stein ist das Tier ein Valheim-Datenpaket (ZDO.Serialize): Art, Stufe, Sterne, Größe, Sattel, Name und alle Werte der
/// GC-Mods (Tierpflege, Zucht) bleiben, die Zeit steht still (Aufwachsen, Trächtigkeit, Fütterung laufen nach dem Beschwören
/// dort weiter, wo sie waren). Leine und Pfosten von GC_Tiere bleiben draußen. Nicht einfangen lassen sich wilde, gerittene
/// Tiere und Tiere in einem fremden Ward.
/// Tod: Das Tier lässt keine Beute und keinen Sattel fallen, seine Seele kehrt in den Stein zurück (SoulRegistry) und ruht dort
/// je nach Stufe des Steins (RestMinutes), danach lässt es sich mit vollem Leben wieder beschwören, so wie es beim Beschwören war.
/// </summary>
internal static class SoulActions
{
	/// <summary>ZDO-String am Tier: Seelen-ID des Steins, zu dem es gehört.</summary>
	internal static readonly int SoulHash = "gc_soul_id".GetStableHashCode();

	/// <summary>
	/// Zeitpunkte am Tier (Weltzeit-Ticks), die im Stein stillstehen: Valheims und die der GC-Mods. Review 07.11.2026: dazu
	/// Valheims letzte Weltzeit der Heilung (lastWorldTime), sonst heilte der erste Schritt nach dem Beschwören die ganze Zeit
	/// im Stein auf einmal.
	/// </summary>
	private static readonly int[] TimeHashes =
	{
		ZDOVars.s_spawnTime, ZDOVars.s_pregnant, ZDOVars.s_tameLastFeeding, ZDOVars.s_worldTimeHash,
		"gc_faint_until".GetStableHashCode(), "gc_leash_provoked".GetStableHashCode(), "gc_whistle_void_until".GetStableHashCode(),
		"gc_unbjorn_at".GetStableHashCode(),
	};
	private static readonly int LeashHolderHash = GcKeys.LeashHolder.GetStableHashCode();
	private static readonly int LeashTiedHash = GcKeys.LeashTied.GetStableHashCode();
	private static readonly int LeashPostHash = GcKeys.LeashPost.GetStableHashCode();
	private static readonly int CareLevelHash = GcKeys.CareLevel.GetStableHashCode();
	/// <summary>EpicLoots Geistertier (Effekt SpiritAnimal): im Tier-ZDO die Spieler-ID seines Herrn (wie GC_Tiere AnimalCare).</summary>
	private static readonly int SpiritHash = "el-spirit".GetStableHashCode();
	/// <summary>Lokis Trugbild (GC_Tiere LeashLoki): nicht dauerhaft, verschwindet ohne Tod.</summary>
	private static readonly int IllusionHash = "gc_illusion".GetStableHashCode();
	/// <summary>Wartezeit nach der Besitzanfrage, bevor ein fremd gerechnetes Tier eingefangen wird (Sekunden).</summary>
	internal const float OwnershipWait = 0.75f;
	/// <summary>So lange muss ein Tier draußen sein, bevor ein verschwundenes (ohne Tod) in den Stein zurückgeholt wird.</summary>
	private const double RescueAfterSeconds = 15.0;

	/// <summary>Sperre nach einer Aktion (Sekunden), gegen Hin und Her im Sekundentakt.</summary>
	private const float Cooldown = 1.5f;
	private static float readyAt;
	private static int aimMask;
	private static int groundMask;
	private static readonly RaycastHit[] Hits = new RaycastHit[32];

	// ------------------------------------------------------------------ Tasten

	internal static void Primary(Player player, ItemDrop.ItemData stone)
	{
		if (!Ready())
		{
			return;
		}
		CheckReturn(stone);
		double rest = SoulStones.RestLeft(stone);
		if (rest > 0.0)
		{
			Gc.TopLeft(GcLoc.Get("gcsl_msg_resting", SoulStones.AnimalText(stone), SoulStones.Clock(rest)));
			return;
		}
		if (SoulStones.HoldsAnimal(stone))
		{
			string soul = SoulStones.Soul(stone)!;
			if (InWorld(soul))
			{
				Gc.TopLeft(GcLoc.Get("gcsl_msg_already_out", SoulStones.AnimalText(stone)));
				return;
			}
			// Review 07.11.2026: Ein Spieler kennt nur die Objekte in seiner Nähe; erst der Server sagt sicher, dass das Tier
			// nicht doch noch irgendwo lebt (z. B. nach einem Absturz mit altem Profil). Beschworen wird mit seiner Antwort.
			readyAt = Time.time + Cooldown;
			SoulRegistry.AskAlive(soul, (alive, died) =>
			{
				Player? local = Player.m_localPlayer;
				ItemDrop.ItemData? held = SoulStones.Held(local);
				if (local == null || held == null || SoulStones.Soul(held) != soul || !SoulStones.HoldsAnimal(held) || SoulStones.RestLeft(held) > 0.0)
				{
					return; // inzwischen etwas anderes in der Hand
				}
				if (alive)
				{
					Gc.TopLeft(GcLoc.Get("gcsl_msg_already_out", SoulStones.AnimalText(held)));
					return;
				}
				Summon(local, held);
			});
			return;
		}
		Character? target = AimCreature(player, SoulStones.CaptureRange.Value);
		if (target == null)
		{
			Gc.TopLeft(GcLoc.Get(SoulStones.IsOut(stone) ? "gcsl_msg_aim_own" : "gcsl_msg_aim_tame", SoulStones.AnimalText(stone)));
			return;
		}
		Capture(player, stone, target);
	}

	internal static void Secondary(Player player, ItemDrop.ItemData stone)
	{
		if (!Ready())
		{
			return;
		}
		CheckReturn(stone);
		string? soul = SoulStones.Soul(stone);
		if (soul == null)
		{
			Gc.TopLeft(GcLoc.Get("gcsl_msg_empty"));
			return;
		}
		if (!SoulStones.IsOut(stone))
		{
			Gc.TopLeft(GcLoc.Get("gcsl_msg_inside", SoulStones.AnimalText(stone)));
			return;
		}
		float range = SoulStones.RecallRange.Value + SoulMagic.Of(stone).Reach;
		Character? animal = FindAnimal(soul, player.transform.position, range);
		if (animal == null)
		{
			SoulRegistry.Ask(soul, force: true); // vielleicht gestorben: dann kehrt die Seele gleich zurück
			Gc.TopLeft(GcLoc.Get("gcsl_msg_not_near", SoulStones.AnimalText(stone), range.ToString("0")));
			RescueIfGone(soul);
			return;
		}
		Capture(player, stone, animal);
	}

	/// <summary>
	/// Review 07.11.2026: Ist das Tier weder lebend in der Welt (der Server kennt alle Objekte) noch gestorben, ist es ohne Tod
	/// verschwunden (Server-Rücksetzen auf eine ältere Speicherung, eine andere Mod hat es entfernt). Dann holt der Stein es
	/// zurück, so wie er es zuletzt kannte (beim Einfangen oder beim letzten Tod); sonst bliebe er für immer „draußen“.
	/// </summary>
	private static void RescueIfGone(string soul)
	{
		ItemDrop.ItemData? stone = SoulStones.Held(Player.m_localPlayer);
		if (stone == null || !SoulStones.IsOut(stone) || !stone.m_customData.ContainsKey(SoulStones.DataKey) || ZNet.instance == null)
		{
			return;
		}
		// Codex review 30.12.2026: the animal may be alive in another world; only the world it was summoned in can say it is gone,
		// otherwise changing worlds would duplicate it
		if (SoulStones.Long(stone, SoulStones.WorldKey) != ZNet.instance.GetWorldUID())
		{
			return;
		}
		long since = SoulStones.Long(stone, SoulStones.SinceKey);
		if (since > 0L && (ZNet.instance.GetTime() - new DateTime(since)).TotalSeconds < RescueAfterSeconds)
		{
			return; // gerade erst beschworen: der Server kennt es vielleicht noch nicht
		}
		SoulRegistry.AskAlive(soul, (alive, died) =>
		{
			Player? local = Player.m_localPlayer;
			ItemDrop.ItemData? held = SoulStones.Held(local);
			if (alive || died > 0L || local == null || held == null || SoulStones.Soul(held) != soul || !SoulStones.IsOut(held))
			{
				return; // lebt noch (zu weit weg) oder ist gestorben (die Seele kehrt über die Todesmeldung zurück)
			}
			held.m_customData.Remove(SoulStones.OutKey);
			long taken = SoulStones.Long(held, SoulStones.TakenKey);
			SoulStones.SetLong(held, SoulStones.SinceKey, taken > 0L ? taken : ZNet.instance.GetTime().Ticks); // Zeit steht seit dem Datenpaket still
			Changed(local);
			SaveProfile();
			SoulStones.Log.LogInfo($"Seelenstein: {SoulStones.AnimalText(held)} war ohne Tod aus der Welt verschwunden und ist zurück im Stein.");
			local.Message(MessageHud.MessageType.Center, GcLoc.Get("gcsl_msg_recalled", SoulStones.AnimalText(held)));
		});
	}

	private static bool Ready()
	{
		if (Time.time < readyAt)
		{
			return false;
		}
		readyAt = Time.time + 0.3f; // gegen doppelte Klicks; nach einer Aktion länger (Cooldown)
		return true;
	}

	// ------------------------------------------------------------------ Einfangen und Zurückholen

	private static void Capture(Player player, ItemDrop.ItemData stone, Character animal)
	{
		if (!CanCapture(stone, animal, out string name))
		{
			return;
		}
		readyAt = Time.time + Cooldown;
		ZNetView view = animal.m_nview;
		if (view.IsOwner())
		{
			Take(player, stone, animal, name);
			return;
		}
		// Review 07.11.2026: Rechnet ein anderes Spiel das Tier, erst den Besitz anfordern und kurz warten: Sonst rechnete der
		// alte Besitzer es noch eine Laufzeit lang weiter (Aufwachsen, Verwandlung), oder zwei Spieler fingen es zugleich mit
		// zwei Steinen ein. Danach wird alles noch einmal geprüft (SoulCaptureWait).
		view.ClaimOwnership();
		animal.gameObject.AddComponent<SoulCaptureWait>().Begin(player, stone, animal);
	}

	/// <summary>Darf dieser Stein dieses Tier jetzt aufnehmen? Meldet den Grund, wenn nicht.</summary>
	internal static bool CanCapture(ItemDrop.ItemData stone, Character animal, out string name)
	{
		name = "";
		ZNetView? view = animal != null ? animal.m_nview : null;
		if (animal == null || view == null || !view.IsValid() || animal.IsPlayer() || animal.IsDead())
		{
			return false;
		}
		name = animal.GetHoverName();
		Tameable? tame = animal.GetComponent<Tameable>();
		if (!animal.IsTamed() || tame == null)
		{
			Gc.TopLeft(GcLoc.Get("gcsl_msg_not_tamed", name));
			return false;
		}
		ZDO zdo = view.GetZDO();
		if (IsSummonedKind(tame, zdo))
		{
			Gc.TopLeft(GcLoc.Get("gcsl_msg_summoned_kind", name));
			return false;
		}
		string? soul = SoulStones.Soul(stone);
		string bound = zdo.GetString(SoulHash, "");
		if (soul != null && bound != soul)
		{
			Gc.TopLeft(GcLoc.Get("gcsl_msg_wrong", SoulStones.AnimalText(stone)));
			return false;
		}
		if (soul == null && bound.Length > 0)
		{
			Gc.TopLeft(GcLoc.Get("gcsl_msg_other_stone", name));
			return false;
		}
		if (soul == null && GcHooks.GetAnimalRefusal(zdo) is string refusal)
		{
			Gc.TopLeft(refusal);
			return false; // GC_Tiere: gehört jemand anderem (Gorduan, 30.12.2026)
		}
		if (tame.m_saddle != null && tame.m_saddle.HaveValidUser())
		{
			Gc.TopLeft(GcLoc.Get("gcsl_msg_ridden", name));
			return false;
		}
		if (!PrivateArea.CheckAccess(animal.transform.position, 0f, flash: true))
		{
			return false; // fremder Ward: Valheim zeigt den Ward an
		}
		return true;
	}

	/// <summary>Das Tier (im eigenen Besitz) in den Stein: Datenpaket, Anzeige, aus der Welt nehmen, Profil speichern.</summary>
	internal static void Take(Player player, ItemDrop.ItemData stone, Character animal, string name)
	{
		ZNetView view = animal.m_nview;
		ZDO zdo = view.GetZDO();
		string? soul = SoulStones.Soul(stone);
		bool recall = soul != null;
		if (soul == null || !stone.m_customData.ContainsKey(SoulStones.SecretKey))
		{
			string secret = Guid.NewGuid().ToString("N");
			stone.m_customData[SoulStones.SecretKey] = secret;
			soul = SoulStones.HashOf(secret);
		}
		zdo.Set(SoulHash, soul);
		zdo.RemoveLong(LeashHolderHash); // Leine und Pfosten von GC_Tiere gehören nicht in den Stein
		zdo.RemoveInt(LeashTiedHash);
		zdo.RemoveVec3(LeashPostHash);
		ZPackage pkg = new();
		zdo.Serialize(pkg);
		long now = ZNet.instance.GetTime().Ticks;
		stone.m_customData[SoulStones.SoulKey] = soul;
		stone.m_customData[SoulStones.DataKey] = Convert.ToBase64String(pkg.GetArray());
		stone.m_customData.Remove(SoulStones.OutKey);
		stone.m_customData.Remove(SoulStones.DeadKey);
		SoulStones.SetLong(stone, SoulStones.SinceKey, now);
		SoulStones.SetLong(stone, SoulStones.TakenKey, now);
		SetDisplay(stone, DisplayName(animal, zdo), Mathf.Max(0, animal.GetLevel() - 1), Mathf.RoundToInt(zdo.GetFloat(CareLevelHash, 0f)));
		Effects.Play(Effects.Vanish, animal.transform.position, animal.transform.rotation);
		ZNetScene.instance.Destroy(animal.gameObject);
		Changed(player);
		SaveProfile();
		readyAt = Time.time + Cooldown;
		player.Message(MessageHud.MessageType.Center, GcLoc.Get(recall ? "gcsl_msg_recalled" : "gcsl_msg_captured", name));
	}

	/// <summary>Name zum Anzeigen: der gegebene Name oder die Art ($enemy_wolf).</summary>
	internal static string DisplayName(Character animal, ZDO zdo)
	{
		string shown = zdo.GetString(ZDOVars.s_tamedName, "");
		return shown.Length > 0 ? shown : animal.m_name;
	}

	private static void SetDisplay(ItemDrop.ItemData stone, string name, int stars, int care)
	{
		if (name.Length > 0)
		{
			stone.m_customData[SoulStones.NameKey] = name;
		}
		SoulStones.SetLong(stone, SoulStones.StarsKey, stars);
		SoulStones.SetLong(stone, SoulStones.CareKey, care);
	}

	/// <summary>
	/// Beschworen statt gezähmt (Review 07.11.2026): Dead Raiser, Spirit Caller und EpicLoots Geistertiere vergehen mit Abstand
	/// oder wenn ihr Herr ausloggt, ohne zu sterben; im Stein umgingen sie ihre Grenzen, und ihr Stein bliebe für immer
	/// „draußen“. Dieselbe Erkennung wie GC_Tiere (AnimalCare.Summoned), dazu Lokis Trugbilder aus GC_Tiere (nicht dauerhaft,
	/// GC_Tiere entfernt sie ohne Tod).
	/// </summary>
	private static bool IsSummonedKind(Tameable tame, ZDO zdo)
	{
		return zdo.GetLong(SpiritHash, 0L) != 0L || zdo.GetLong(IllusionHash, 0L) != 0L || !zdo.Persistent
			|| tame.m_unsummonDistance > 0f || tame.m_unsummonOnOwnerLogoutSeconds > 0f || tame.m_levelUpOwnerSkill != Skills.SkillType.None;
	}

	/// <summary>
	/// Review 07.11.2026: Einfangen, Beschwören und die Rückkehr der Seele ändern die Welt sofort, der Stein steht aber nur im
	/// Spielerprofil, das Valheim sonst nur alle 30 Minuten speichert. Ein Absturz dazwischen verdoppelte das Tier oder ließe es
	/// verschwinden; deshalb gleich das Profil speichern. Nur Spielerdaten und Datei, ohne Karte und ohne Valheims
	/// Speicher-Zähler (Game.SavePlayerProfile setzt ihn zurück; beim Host verschöbe jede Aktion die Welt-Speicherung, und die
	/// Karte zu schreiben ruckelt).
	/// </summary>
	internal static void SaveProfile()
	{
		Game? game = Game.instance;
		if (game == null || Player.m_localPlayer == null)
		{
			return;
		}
		float timer = game.m_saveTimer;
		SkipMapSave = true;
		try
		{
			game.SavePlayerProfile(false); // Valheims eigener Weg (Cloud-Speicher, Kontingent), die Karte überspringt SoulMapSavePatch
		}
		catch (Exception e)
		{
			SoulStones.Log.LogWarning($"Seelenstein: Profil nicht gespeichert ({e.GetBaseException().Message}).");
		}
		finally
		{
			SkipMapSave = false;
			game.m_saveTimer = timer; // die Welt-Speicherung des Hosts bleibt in ihrem Takt
		}
	}

	/// <summary>Während SaveProfile: Minimap.SaveMapData auslassen (die Karte speichert Valheim beim nächsten eigenen Speichern).</summary>
	internal static bool SkipMapSave;

	// ------------------------------------------------------------------ Beschwören

	private static void Summon(Player player, ItemDrop.ItemData stone)
	{
		// ob das Tier schon in der Welt ist, haben Primary (geladene Welt) und der Server (ganze Welt) schon geprüft
		SoulBonus bonus = SoulMagic.Of(stone);
		float range = SoulStones.SummonRange.Value + bonus.Reach;
		Vector3 origin = player.transform.position;
		Character? enemy = null;
		Vector3 point;
		if (Aim(player, range, out RaycastHit hit, out Character? aimed) && Vector3.Distance(origin, hit.point) <= range + 1f)
		{
			if (aimed != null)
			{
				// neben das Wesen, auf deiner Seite
				Vector3 away = origin - aimed.transform.position;
				away.y = 0f;
				if (away.sqrMagnitude < 0.01f)
				{
					away = -player.transform.forward;
				}
				point = aimed.transform.position + away.normalized * (aimed.GetRadius() + 1.5f);
				point.y = Ground(point, aimed.transform.position.y);
				if (!aimed.IsPlayer() && !aimed.IsTamed() && !aimed.IsDead() && BaseAI.IsEnemy(player, aimed))
				{
					enemy = aimed;
				}
			}
			else
			{
				point = hit.point;
			}
		}
		else
		{
			point = origin + player.transform.forward * 3f;
			point.y = Ground(point, origin.y);
		}
		Vector3 look = (enemy != null ? enemy.transform.position : origin) - point;
		look.y = 0f;
		Quaternion rotation = look.sqrMagnitude > 0.01f ? Quaternion.LookRotation(look) : player.transform.rotation;
		Character? animal = Spawn(stone, point + Vector3.up * 0.1f, rotation, player, bonus);
		if (animal == null)
		{
			Gc.TopLeft(GcLoc.Get("gcsl_msg_failed"));
			return;
		}
		SoulBonusPatches.Burst(animal, player, bonus.Burst); // Seelenstoß (EpicLoot)
		stone.m_customData[SoulStones.OutKey] = "1";
		SoulStones.SetLong(stone, SoulStones.WorldKey, ZNet.instance.GetWorldUID());
		SoulStones.SetLong(stone, SoulStones.SinceKey, ZNet.instance.GetTime().Ticks); // ab jetzt draußen: ältere Todesmeldungen gelten nicht
		stone.m_customData.Remove(SoulStones.DeadKey);
		Changed(player);
		SaveProfile();
		Effects.Play(Effects.Cast, origin, player.transform.rotation);
		Effects.Play(Effects.Appear, animal.transform.position, animal.transform.rotation);
		MonsterAI? ai = animal.GetComponent<MonsterAI>();
		if (ai != null && enemy != null)
		{
			animal.gameObject.AddComponent<SoulFight>().Begin(ai, enemy, player);
		}
		else if (ai != null)
		{
			ai.ResetPatrolPoint();
			ai.SetFollowTarget(player.gameObject);
		}
		readyAt = Time.time + Cooldown;
		string name = animal.GetHoverName();
		player.Message(MessageHud.MessageType.Center, enemy != null ? GcLoc.Get("gcsl_msg_summoned_attack", name, enemy.GetHoverName()) : GcLoc.Get("gcsl_msg_summoned", name));
	}

	/// <summary>
	/// Das Tier aus dem Datenpaket des Steins in die Welt setzen: neues ZDO mit allen Werten, die stillstehende Zeit nachgeschoben,
	/// dann das Objekt wie Valheims ZNetScene (CreateObject). Nach dem Tod mit vollem Leben.
	/// </summary>
	private static Character? Spawn(ItemDrop.ItemData stone, Vector3 point, Quaternion rotation, Player summoner, SoulBonus bonus)
	{
		if (!stone.m_customData.TryGetValue(SoulStones.DataKey, out string data) || ZNetScene.instance == null || ZDOMan.instance == null)
		{
			return null;
		}
		byte[] bytes;
		try
		{
			bytes = Convert.FromBase64String(data);
		}
		catch (FormatException)
		{
			SoulStones.Log.LogWarning("Seelenstein: Datenpaket des Tiers nicht lesbar.");
			return null;
		}
		ZPackage pkg = new(bytes);
		pkg.ReadUShort(); // Kennzeichen, dann die Art (wie ZDO.Deserialize)
		int prefab = pkg.ReadInt();
		pkg.SetPos(0);
		if (ZNetScene.instance.GetPrefab(prefab) == null)
		{
			SoulStones.Log.LogWarning($"Seelenstein: Art {prefab} gibt es nicht (Mod entfernt?), das Tier bleibt im Stein.");
			return null;
		}
		ZDO zdo = ZDOMan.instance.CreateNewZDO(point, prefab);
		try
		{
			zdo.Deserialize(pkg);
		}
		catch (Exception e)
		{
			// Review 07.11.2026: sonst bliebe das halbe ZDO stehen und Valheim erzeugte das Tier, während der Stein es noch hält
			ZDOMan.instance.DestroyZDO(zdo);
			SoulStones.Log.LogWarning($"Seelenstein: Datenpaket des Tiers defekt ({e.GetBaseException().Message}), das Tier bleibt im Stein.");
			return null;
		}
		zdo.SetPosition(point);
		zdo.SetRotation(rotation);
		// Review 07.11.2026: auf einem Schiff oder Karren eingefangen hinge das Tier sonst bei allen anderen noch daran
		zdo.UpdateConnection(ZDOExtraData.ConnectionType.SyncTransform, ZDOID.None);
		zdo.Set(ZDOVars.s_attachJointHash, "");
		zdo.Persistent = true; // ein Tier, kein Trugbild (Review 07.11.2026)
		zdo.RemoveLong(IllusionHash);
		zdo.RemoveLong(LeashHolderHash); // Leine und Pfosten von GC_Tiere bleiben draußen (auch im Stand beim Tod)
		zdo.RemoveInt(LeashTiedHash);
		zdo.RemoveVec3(LeashPostHash);
		long since = SoulStones.Long(stone, SoulStones.SinceKey);
		long shift = since > 0L ? ZNet.instance.GetTime().Ticks - since : 0L;
		if (shift > 0L)
		{
			foreach (int hash in TimeHashes)
			{
				long value = zdo.GetLong(hash, 0L);
				if (value != 0L)
				{
					zdo.Set(hash, value + shift);
				}
			}
		}
		zdo.Set(ZDOVars.s_follow, summoner.GetPlayerName());
		zdo.Set(ZDOVars.s_patrol, false);
		GcHooks.TellAnimalSummoned(zdo, summoner); // GC_Tiere: gehört dem, der es beschwört
		SoulBonusPatches.Write(zdo, bonus); // EpicLoot-Effekte des Steins am Tier, vor dem Leben (mehr Leben zählt schon)
		GameObject? go = ZNetScene.instance.CreateObject(zdo);
		Character? animal = go != null ? go.GetComponent<Character>() : null;
		if (animal == null)
		{
			if (go != null)
			{
				ZNetScene.instance.Destroy(go);
			}
			return null;
		}
		if (stone.m_customData.ContainsKey(SoulStones.DeadKey))
		{
			animal.SetHealth(animal.GetMaxHealth()); // nach der Ruhezeit mit vollem Leben
		}
		return animal;
	}

	// ------------------------------------------------------------------ Rückkehr nach dem Tod

	/// <summary>
	/// Ist das Tier dieses Steins gestorben (SoulRegistry kennt den Zeitpunkt), kehrt seine Seele zurück: Der Stein hält es
	/// wieder, so wie es beim Tod war, und ruht bis Todeszeit + Ruhezeit der Stufe. Nur für Steine im eigenen Inventar, sonst
	/// wird nur nachgefragt.
	/// Review 07.11.2026: Der Stand beim Tod ersetzt den vom Einfangen (sonst kämen ein abgenommener Sattel oder eine schon
	/// geborene Trächtigkeit nach jedem Tod wieder), seine Zeit steht ab dem Tod still. Eine Todesmeldung von vor dem jetzigen
	/// Beschwören ist veraltet (eine verlorene Abmeldung) und gibt das lebende Tier nicht noch einmal frei.
	/// </summary>
	internal static void CheckReturn(ItemDrop.ItemData stone)
	{
		string? soul = SoulStones.Soul(stone);
		Player? player = Player.m_localPlayer;
		if (soul == null || !SoulStones.IsOut(stone) || player == null)
		{
			return;
		}
		if (!SoulRegistry.Known.TryGetValue(soul, out SoulRegistry.Death death))
		{
			SoulRegistry.Ask(soul, force: false);
			return;
		}
		if (!player.GetInventory().ContainsItem(stone))
		{
			return; // in einer Kiste: erst, wenn du ihn nimmst
		}
		if (death.Died < SoulStones.Long(stone, SoulStones.SinceKey))
		{
			SoulRegistry.Forget(soul, death.Died); // gestorben vor dem jetzigen Beschwören: veraltet
			return;
		}
		if (death.Final)
		{
			SoulRegistry.Ask(soul, force: false); // the server's answer comes back through CheckReturns, which removes the stone
			return;
		}
		if (death.Data != null && death.Data.Length > 0)
		{
			stone.m_customData[SoulStones.DataKey] = Convert.ToBase64String(death.Data);
			SetDisplay(stone, death.Name, death.Stars, death.Care); // aufgewachsen oder verwandelt: so, wie es jetzt ist
		}
		SoulStones.SetLong(stone, SoulStones.SinceKey, death.Died); // ab dem Tod steht die Zeit des Tiers still
		SoulStones.SetLong(stone, SoulStones.TakenKey, death.Died);
		stone.m_customData.Remove(SoulStones.OutKey);
		stone.m_customData[SoulStones.DeadKey] = "1";
		double rest = SoulStones.RestSeconds(stone, stone.m_quality); // Kürzere Ruhe (EpicLoot)
		SoulStones.SetLong(stone, SoulStones.RestKey, new DateTime(death.Died).AddSeconds(rest).Ticks);
		SoulRegistry.Forget(soul, death.Died);
		Changed(player);
		SaveProfile();
		player.Message(MessageHud.MessageType.Center, GcLoc.Get("gcsl_msg_returned", SoulStones.AnimalText(stone), SoulStones.Clock(SoulStones.RestLeft(stone))));
	}

	/// <summary>Nach einer Antwort von SoulRegistry: alle Steine im eigenen Inventar prüfen.</summary>
	internal static void CheckReturns()
	{
		Player? player = Player.m_localPlayer;
		if (player == null)
		{
			return;
		}
		foreach (ItemDrop.ItemData item in new List<ItemDrop.ItemData>(player.GetInventory().GetAllItems()))
		{
			if (SoulStones.IsStone(item) && !Crumble(player, item))
			{
				CheckReturn(item);
			}
		}
	}

	/// <summary>The animal of this stone was slaughtered: the stone goes with it.</summary>
	private static bool Crumble(Player player, ItemDrop.ItemData stone)
	{
		if (SoulStones.Soul(stone) is not string soul || !SoulStones.IsOut(stone) || !SoulRegistry.Known.TryGetValue(soul, out SoulRegistry.Death death)
			|| !death.Final || death.Died < SoulStones.Long(stone, SoulStones.SinceKey))
		{
			return false;
		}
		string animal = SoulStones.AnimalText(stone);
		player.UnequipItem(stone, false);
		player.GetInventory().RemoveItem(stone);
		SoulRegistry.Forget(soul, death.Died);
		Changed(player);
		SaveProfile();
		player.Message(MessageHud.MessageType.Center, GcLoc.Get("gcsl_msg_crumbled", animal));
		return true;
	}

	// ------------------------------------------------------------------ Hilfen

	/// <summary>
	/// Ist das Tier dieser Seele noch irgendwo in der Welt, die dieses Spiel kennt (geladene Wesen in jeder Entfernung und alle
	/// bekannten Objekte)? Review 07.11.2026: Die Suche bis 200 m übersah ein Tier, das nach einem Absturz noch lebte.
	/// </summary>
	internal static bool InWorld(string soul)
	{
		foreach (Character character in Character.GetAllCharacters())
		{
			ZNetView? view = character.m_nview;
			if (!character.IsPlayer() && !character.IsDead() && view != null && view.IsValid() && view.GetZDO().GetString(SoulHash, "") == soul)
			{
				return true;
			}
		}
		if (ZDOMan.instance != null)
		{
			foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
			{
				if (zdo.GetString(SoulHash, "") == soul)
				{
					return true;
				}
			}
		}
		return false;
	}

	/// <summary>Das Tier mit dieser Seele in der Nähe (geladene Welt), sonst null.</summary>
	internal static Character? FindAnimal(string soul, Vector3 near, float range)
	{
		foreach (Character character in Character.GetAllCharacters())
		{
			ZNetView? view = character.m_nview;
			if (character.IsPlayer() || character.IsDead() || view == null || !view.IsValid()
				|| Vector3.Distance(near, character.transform.position) > range)
			{
				continue;
			}
			if (view.GetZDO().GetString(SoulHash, "") == soul)
			{
				return character;
			}
		}
		return null;
	}

	private static Character? AimCreature(Player player, float range)
	{
		if (!Aim(player, range + 5f, out _, out Character? character) || character == null)
		{
			return null;
		}
		return Vector3.Distance(player.transform.position, character.transform.position) <= range + character.GetRadius() ? character : null;
	}

	/// <summary>Nächster Treffer unter dem Fadenkreuz (Boden, Bauteile, Wesen); der eigene Spieler zählt nicht.</summary>
	private static bool Aim(Player player, float range, out RaycastHit hit, out Character? character)
	{
		hit = default;
		character = null;
		GameCamera? camera = GameCamera.instance;
		if (camera == null)
		{
			return false;
		}
		if (aimMask == 0)
		{
			aimMask = LayerMask.GetMask("Default", "static_solid", "Default_small", "piece", "terrain", "vehicle", "character", "character_net", "character_ghost", "character_noenv");
		}
		Transform view = camera.transform;
		float reach = range + Vector3.Distance(view.position, player.transform.position); // die Kamera steht hinter dem Spieler
		int count = Physics.RaycastNonAlloc(view.position, view.forward, Hits, reach, aimMask, QueryTriggerInteraction.Ignore);
		float best = float.MaxValue;
		for (int i = 0; i < count; i++)
		{
			RaycastHit candidate = Hits[i];
			if (candidate.distance >= best)
			{
				continue;
			}
			Character? owner = candidate.collider.GetComponentInParent<Character>();
			if (owner == player)
			{
				continue;
			}
			best = candidate.distance;
			hit = candidate;
			character = owner;
		}
		return best < float.MaxValue;
	}

	private static float Ground(Vector3 at, float fallback)
	{
		if (groundMask == 0)
		{
			groundMask = LayerMask.GetMask("Default", "static_solid", "Default_small", "piece", "terrain", "vehicle");
		}
		return Physics.Raycast(new Vector3(at.x, fallback + 20f, at.z), Vector3.down, out RaycastHit hit, 60f, groundMask, QueryTriggerInteraction.Ignore) ? hit.point.y : fallback;
	}

	/// <summary>Das Inventar hat sich geändert (der Stein trägt jetzt anderes): speichern und neu zeichnen lassen.</summary>
	private static void Changed(Player player) => player.GetInventory().Changed();
}

/// <summary>
/// Einfangen eines Tiers, das ein anderes Spiel rechnet (Review 07.11.2026): Nach der Besitzanfrage OwnershipWait Sekunden
/// warten, dann nur einfangen, wenn das Tier uns noch gehört und Stein und Tier noch zusammenpassen (sonst hat ein anderer
/// Spieler es inzwischen eingefangen oder den Besitz zurückgeholt).
/// </summary>
internal sealed class SoulCaptureWait : MonoBehaviour
{
	private Player? player;
	private ItemDrop.ItemData? stone;
	private Character? animal;
	private string? soul;
	private float at;

	internal void Begin(Player who, ItemDrop.ItemData item, Character target)
	{
		player = who;
		stone = item;
		animal = target;
		soul = SoulStones.Soul(item);
		at = Time.time + SoulActions.OwnershipWait;
	}

	private void Update()
	{
		if (Time.time < at)
		{
			return;
		}
		Destroy(this);
		if (player == null || stone == null || animal == null || player != Player.m_localPlayer || !player.GetInventory().ContainsItem(stone)
			|| SoulStones.Soul(stone) != soul || (soul != null && !SoulStones.IsOut(stone)))
		{
			return; // Stein weggelegt oder inzwischen anders belegt
		}
		ZNetView? view = animal.m_nview;
		if (view == null || !view.IsValid() || !view.IsOwner())
		{
			Gc.TopLeft(GcLoc.Get("gcsl_msg_failed"));
			return; // ein anderes Spiel hat das Tier behalten
		}
		if (SoulActions.CanCapture(stone, animal, out string name))
		{
			SoulActions.Take(player, stone, animal, name);
		}
	}
}

/// <summary>
/// Auf einen Gegner beschworen (Gorduan, 07.11.2026: „wird dieser auch direkt angegriffen“): Valheims KI eines folgenden zahmen
/// Tiers ließe ein Ziel fallen, das weiter als seine Wahrnehmung vom Spieler steht. Deshalb wacht das Tier erst an der Stelle,
/// an der es erschien, und hält den Gegner als Ziel; ist er besiegt, entkommen oder nach einer Minute folgt es dir.
/// </summary>
internal sealed class SoulFight : MonoBehaviour
{
	private const float MaxSeconds = 60f;
	private const float LoseDistance = 40f;

	private MonsterAI? ai;
	private Character? target;
	private Player? summoner;
	private float until;

	internal void Begin(MonsterAI monster, Character enemy, Player player)
	{
		ai = monster;
		target = enemy;
		summoner = player;
		until = Time.time + MaxSeconds;
		ai.SetFollowTarget(null);
		ai.m_nview.GetZDO().Set(ZDOVars.s_follow, "");
		ai.SetPatrolPoint();
		Hold();
	}

	private void Hold()
	{
		if (ai == null || target == null)
		{
			return;
		}
		ai.SetAlerted(true);
		if (ai.m_targetCreature == null)
		{
			ai.m_targetCreature = target;
			ai.m_lastKnownTargetPos = target.transform.position;
			ai.m_beenAtLastPos = false;
			ai.m_targetStatic = null;
		}
	}

	private void Update()
	{
		if (ai == null || ai.m_nview == null || !ai.m_nview.IsValid() || !ai.m_nview.IsOwner())
		{
			Destroy(this);
			return;
		}
		if (target != null && !target.IsDead() && Time.time < until && Vector3.Distance(transform.position, target.transform.position) < LoseDistance)
		{
			Hold();
			return;
		}
		if (summoner != null)
		{
			ai.ResetPatrolPoint();
			ai.SetFollowTarget(summoner.gameObject);
			ai.m_nview.GetZDO().Set(ZDOVars.s_follow, summoner.GetPlayerName());
		}
		Destroy(this);
	}
}

/// <summary>Valheims eigene Effekte (Gorduan: Valheim-Ambiente): Geister-Beschwörung beim Erscheinen und Verschwinden.</summary>
internal static class Effects
{
	internal static readonly string[] Vanish = { "fx_summon_spirit_spawn", "fx_raven_despawn" };
	internal static readonly string[] Appear = { "fx_summon_spirit_spawn", "fx_summon_start" };
	internal static readonly string[] Cast = { "fx_summon_start" };

	internal static void Play(string[] names, Vector3 at, Quaternion rotation)
	{
		if (ZNetScene.instance == null)
		{
			return;
		}
		foreach (string name in names)
		{
			GameObject? prefab = ZNetScene.instance.GetPrefab(name);
			if (prefab != null)
			{
				UnityEngine.Object.Instantiate(prefab, at, rotation); // mit ZNetView: alle in der Nähe sehen es
				return;
			}
		}
	}
}

/// <summary>Tasten mit dem Stein in der Hand: Linksklick einfangen/beschwören/zurückholen, Rechtsklick zurückholen aus der Ferne.</summary>
[HarmonyPatch(typeof(Player), nameof(Player.SetControls))]
internal static class SoulControlPatch
{
	private static void Prefix(Player __instance, ref bool attack, ref bool attackHold, ref bool secondaryAttack, ref bool secondaryAttackHold, ref bool block, ref bool blockHold)
	{
		if (__instance != Player.m_localPlayer || __instance.GetDoodadController() is Sadle)
		{
			return; // beim Reiten gehören die Tasten dem Reittier
		}
		ItemDrop.ItemData? stone = SoulStones.Held(__instance);
		if (stone == null)
		{
			return;
		}
		if (!__instance.IsAttached() && !__instance.InEmote() && __instance.GetDoodadController() == null)
		{
			if (attack)
			{
				SoulActions.Primary(__instance, stone);
			}
			if (block)
			{
				SoulActions.Secondary(__instance, stone);
			}
			attack = false;
			attackHold = false;
			secondaryAttack = false;
			secondaryAttackHold = false;
		}
		block = false;
		blockHold = false;
		__instance.m_blocking = false;
	}
}

/// <summary>Beim Speichern des Profils durch den Seelenstein die Karte auslassen (sonst ruckelt jede Aktion).</summary>
[HarmonyPatch(typeof(Minimap), nameof(Minimap.SaveMapData))]
internal static class SoulMapSavePatch
{
	private static bool Prefix() => !SoulActions.SkipMapSave;
}

/// <summary>Stein in die Hand genommen: kurzer Hinweis und nachfragen, ob ein beschworenes Tier inzwischen gestorben ist.</summary>
[HarmonyPatch(typeof(Humanoid), nameof(Humanoid.EquipItem))]
internal static class SoulEquipPatch
{
	private static void Postfix(Humanoid __instance, ItemDrop.ItemData item, bool __result)
	{
		if (!__result || __instance != Player.m_localPlayer || !SoulStones.IsStone(item) || !SoulStones.On)
		{
			return;
		}
		SoulActions.CheckReturn(item);
		Gc.TopLeft(GcLoc.Get(SoulStones.Soul(item) == null ? "gcsl_hint_empty" : "gcsl_hint_bound"));
	}
}

/// <summary>
/// Tod eines Tiers mit Seele (beim Besitzer, vor Valheims Beute): keine Beute und kein Sattel (die Seele kehrt mit allem zurück,
/// sonst ließen sich Fleisch und Sättel vermehren), und SoulRegistry merkt sich den Zeitpunkt und das Tier, wie es jetzt ist
/// (Review 07.11.2026: das kehrt in den Stein zurück, nicht der Stand vom Einfangen).
/// </summary>
[HarmonyPatch(typeof(Character), nameof(Character.OnDeath))]
internal static class SoulDeathPatch
{
	/// <summary>Ein Tier mit Seele stirbt gerade (in Character.OnDeath, dort entstehen Leiche und Beute).</summary>
	internal static bool Dying;

	private static void Prefix(Character __instance, bool __runOriginal)
	{
		Dying = false;
		ZNetView? view = __instance.m_nview;
		if (!__runOriginal || __instance.IsPlayer() || view == null || !view.IsValid() || !view.IsOwner())
		{
			return; // eine andere Mod lässt es nicht sterben (z. B. Lokis Trugbild in GC_Tiere): keine Todesmeldung
		}
		ZDO zdo = view.GetZDO();
		string soul = zdo.GetString(SoulActions.SoulHash, "");
		if (soul.Length == 0)
		{
			return;
		}
		if (SoulEnd.Slaughtered(__instance, zdo))
		{
			// for good: the stone crumbles, the animal dies like any other, with loot and saddle
			SoulRegistry.ReportDeath(soul, SoulActions.DisplayName(__instance, zdo), 0, -1, System.Array.Empty<byte>());
			zdo.Set(SoulActions.SoulHash, "");
			return;
		}
		Dying = true;
		__instance.GetComponent<CharacterDrop>()?.SetDropsEnabled(false);
		Tameable? tame = __instance.GetComponent<Tameable>();
		if (tame != null)
		{
			tame.m_dropSaddleOnDeath = false;
		}
		ZPackage pkg = new();
		zdo.Serialize(pkg);
		SoulRegistry.ReportDeath(soul, SoulActions.DisplayName(__instance, zdo), Mathf.Max(0, __instance.GetLevel() - 1),
			Mathf.RoundToInt(zdo.GetFloat(GcKeys.CareLevel.GetStableHashCode(), 0f)), pkg.GetArray());
	}

	private static void Finalizer() => Dying = false;
}

/// <summary>
/// Review 07.11.2026: Die Leiche speichert ihre Beute selbst (Ragdoll.Setup → SaveLootList, ohne SetDropsEnabled zu fragen)
/// und lässt sie beim Verschwinden fallen: Beschwören, schlachten, Ruhezeit, wieder. Deshalb bekommt die Leiche eines Tiers
/// mit Seele keine Beuteliste.
/// </summary>
[HarmonyPatch(typeof(Ragdoll), nameof(Ragdoll.Setup))]
internal static class SoulRagdollPatch
{
	private static void Prefix(ref CharacterDrop characterDrop)
	{
		if (SoulDeathPatch.Dying)
		{
			characterDrop = null!;
		}
	}
}

/// <summary>
/// Dazu jede Beuteliste eines Tiers mit Seele leer, als Letztes (nach der Mehrbeute von GC_Tierarten und Zusätzen anderer
/// Mods wie EpicLoot), egal auf welchem Weg sie entsteht.
/// </summary>
[HarmonyPatch(typeof(CharacterDrop), nameof(CharacterDrop.GenerateDropList))]
internal static class SoulDropListPatch
{
	[HarmonyPriority(Priority.Last)]
	private static void Postfix(CharacterDrop __instance, List<KeyValuePair<GameObject, int>> __result)
	{
		if (__result == null || __result.Count == 0)
		{
			return;
		}
		Character? character = __instance.m_character;
		ZNetView? view = character != null ? character.m_nview : null;
		if (SoulDeathPatch.Dying || (view != null && view.IsValid() && view.GetZDO().GetString(SoulActions.SoulHash, "").Length > 0))
		{
			__result.Clear();
		}
	}
}

/// <summary>
/// Review 07.11.2026: Valheims Aufwachsen legt das große Tier neu an und löscht das Junge ohne Tod (Growup.GrowUpdate). Die
/// Seele zieht mit, sonst bliebe der Stein für immer „draußen“ und das große Tier gehörte zu keinem Stein. (Die Verwandlung
/// Bär → Unbjørn in GC_Tierarten nimmt die Seele selbst mit.)
/// </summary>
[HarmonyPatch(typeof(Growup), "GrowUpdate")]
internal static class SoulGrowupPatch
{
	/// <summary>Das Junge mit Seele, das gerade aufwächst (beim Besitzer).</summary>
	internal static ZDO? Young;

	private static void Prefix(Growup __instance)
	{
		Young = null;
		ZNetView? view = __instance.GetComponent<ZNetView>();
		if (view != null && view.IsValid() && view.IsOwner() && view.GetZDO().GetString(SoulActions.SoulHash, "").Length > 0)
		{
			Young = view.GetZDO();
		}
	}

	private static void Finalizer() => Young = null;
}

/// <summary>Das große Tier entsteht (im Aufwachsen): Seele und Stein-Effekte vom Jungen übernehmen.</summary>
[HarmonyPatch(typeof(Character), "Awake")]
internal static class SoulGrowupAwakePatch
{
	private static void Postfix(Character __instance)
	{
		ZDO? from = SoulGrowupPatch.Young;
		ZNetView? view = __instance.m_nview;
		if (from == null || view == null || !view.IsValid() || view.GetZDO() == from || __instance.IsPlayer())
		{
			return;
		}
		SoulGrowupPatch.Young = null; // nur das erste neue Wesen
		SoulCarry.Copy(from, view.GetZDO());
	}
}

/// <summary>Seele und Stein-Effekte von einem Tier auf das Tier, das an seine Stelle tritt.</summary>
internal static class SoulCarry
{
	internal static void Copy(ZDO from, ZDO to)
	{
		string soul = from.GetString(SoulActions.SoulHash, "");
		if (soul.Length == 0)
		{
			return;
		}
		to.Set(SoulActions.SoulHash, soul);
		foreach (int hash in SoulBonusPatches.FloatHashes)
		{
			float value = from.GetFloat(hash, 0f);
			if (value > 0f)
			{
				to.Set(hash, value);
			}
		}
		long shield = from.GetLong(SoulBonusPatches.ShieldHash, 0L);
		if (shield != 0L)
		{
			to.Set(SoulBonusPatches.ShieldHash, shield);
		}
		from.Set(SoulActions.SoulHash, ""); // das alte gehört zu keinem Stein mehr (es verschwindet gleich)
	}
}
