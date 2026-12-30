using System;
using System.Collections.Generic;
using UnityEngine;

namespace GC.Shared;

/// <summary>Wie ein wildes Tier gezähmt wird (GC_Tierarten).</summary>
public enum GcTaming
{
	/// <summary>Wie in Valheim (Monster-KI).</summary>
	Normal,

	/// <summary>Gar nicht (Unbjørn, abgeschaltete Art).</summary>
	Blocked,

	/// <summary>Mit der einfachen Tier-KI (Hirsch, Hase, Robbe), zähmt GC_Tierarten selbst.</summary>
	SimpleAI,
}

/// <summary>
/// Verbindungsstellen zwischen GC-Mods (GC-SDK). Eine Mod, die etwas anbietet, setzt hier beim Start ihren Teil;
/// eine Mod, die es nutzt, fragt nur hier nach. Fehlt die anbietende Mod, bleibt der Eintrag leer und die nutzende
/// Mod läuft ohne diesen Teil weiter. So kennt keine Mod die Typen einer anderen.
/// </summary>
public static class GcHooks
{
	// ------------------------------------------------------------------ Dungeon-Karte → Kompass

	/// <summary>GC_DungeonKarte: Ist die große Dungeon-Karte gerade offen? (Der Kompass blendet sich dann aus.)</summary>
	public static Func<bool>? DungeonMapLargeOpen;

	public static bool IsDungeonMapLargeOpen()
	{
		try
		{
			return DungeonMapLargeOpen != null && DungeonMapLargeOpen();
		}
		catch
		{
			return false;
		}
	}

	// ------------------------------------------------------------------ Portalschutz → Portalnamen

	/// <summary>GC_Portalschutz: läuft er gerade?</summary>
	public static Func<bool>? PortalGuardActive;

	/// <summary>GC_Portalschutz: Portal umbenennen und den vorherigen Namen merken (ohne zweite Rückfrage).</summary>
	public static Action<TeleportWorld, string>? PortalRename;

	public static bool IsPortalGuardActive()
	{
		try
		{
			return PortalGuardActive != null && PortalGuardActive();
		}
		catch
		{
			return false;
		}
	}

	// ------------------------------------------------------------------ Tierarten → Tiere

	/// <summary>GC_Tierarten: Höchststufe einer Tierart (Prefab-Hash). Ohne GC_Tierarten gilt 150 für alle.</summary>
	public static Func<int, float>? SpeciesMaxLevel;

	/// <summary>GC_Tierarten: Grenze der wirksamen Stufe für die Boni (Grenze A). Ohne GC_Tierarten 150.</summary>
	public static Func<float>? SpeciesEffectCap;

	/// <summary>GC_Tierarten: Ist das Ziel für einen Angriffsbefehl ein Feind (ohne den Bärenfrieden)? Ohne: Valheims Feindschaft.</summary>
	public static Func<Character, Character, bool>? SpeciesEnemyForOrder;

	/// <summary>GC_Tierarten: Wie wird dieses wilde Tier gezähmt? Ohne: wie in Valheim.</summary>
	public static Func<Character, GcTaming>? SpeciesTaming;

	// ------------------------------------------------------------------ Walküren-Transport → Tiere (Walkürenpfeife)

	/// <summary>GC_WalkuerenTransport: ist der Transport an? (Ohne die Mod gibt es die Walkürenpfeife nicht.)</summary>
	public static Func<bool>? CourierOn;

	/// <summary>GC_WalkuerenTransport: Pfiff mit der Walkürenpfeife; true = die Walküre übernimmt, die Tiere bekommen keinen Befehl.</summary>
	public static Func<Player, ItemDrop.ItemData, bool>? CourierWhistle;

	/// <summary>GC_WalkuerenTransport: Zeile im Tooltip der Walkürenpfeife (wo dein Karren ist).</summary>
	public static Func<string>? CourierTooltip;

	public static bool IsCourierOn()
	{
		try
		{
			return CourierOn != null && CourierOn();
		}
		catch
		{
			return false;
		}
	}

	// ------------------------------------------------------------------ Futterfolge → Tiere (Zucht)

	/// <summary>
	/// GC_Futterfolge: Stufe des Partners für das Junge, das dieses Muttertier gerade bekommt (der beste satte Partner beim
	/// Trächtigwerden). Null = unbekannt, dann nimmt GC_Tiere wie bisher das nächste zahme Tier seiner Art.
	/// </summary>
	public static Func<Procreation, float?>? MateLevel;

	public static float? GetMateLevel(Procreation parent)
	{
		try
		{
			return MateLevel?.Invoke(parent);
		}
		catch
		{
			return null;
		}
	}

	// ------------------------------------------------------------------ Futtertrog ↔ Tiere, Tierarten, Futterfolge

	/// <summary>
	/// GC_Tiere: Ein Tier hat ein Stück aus einem Futtertrog gefressen (Futtertröge in GC_Tiere, beim Besitzer des Tiers). Wer es
	/// hineingelegt hat (Sitzung, Spieler-ID, Tierpflege-Stufe beim Einlegen, −1 = unbekannt), wird sein Fütterer und bekommt
	/// Erfahrung wie für hingeworfenes Futter. Ohne GC_Tiere passiert nichts.
	/// </summary>
	public static Action<Tameable, long, long, float>? TroughFed;

	/// <summary>GC_Tiere: Tierpflege-Stufe des Spielers dieser Sitzung (beim Einlegen in einen Futtertrog). Ohne GC_Tiere −1.</summary>
	public static Func<long, float>? CareSkillOfSession;

	/// <summary>GC_Tierarten: Futter (m_shared.m_name), das Tiere über Valheims Futterlisten hinaus fressen (Bär, Nixe, Hirsch, Hase, Robbe).</summary>
	public static Func<IEnumerable<string>>? SpeciesFoods;

	/// <summary>
	/// GC_Tierarten: Futter (m_shared.m_name) eines Tiers mit Valheims einfacher Tier-KI (Hirsch, Hase, Robbe), wenn es wie Tiere
	/// mit Monster-KI selbst Futter sucht (Graze); null, wenn es keins sucht. Ohne GC_Tierarten fressen solche Tiere nie.
	/// </summary>
	public static Func<Character, ICollection<string>?>? GrazeFoods;

	/// <summary>GC_Tierarten: Läuft dieses Tier mit einfacher Tier-KI gerade zu Futter am Boden (Graze)?</summary>
	public static Func<BaseAI, bool>? GrazeTarget;

	/// <summary>GC_Futterfolge: Faktor auf Valheims Futter-Suchradius für dieses Tier (1, wenn die Mod es nicht führt).</summary>
	public static Func<MonsterAI, float>? FeedRangeFactor;

	/// <summary>
	/// GC_Futterfolge: Darf dieses Tier jetzt an einem Futterplatz fressen (Futtertrog: Stelle, Stücke, die es dort frisst), oder
	/// lässt es ranghöheren Tieren seiner Sorte den Vortritt? Ohne GC_Futterfolge immer ja (der nächste Trog zuerst).
	/// </summary>
	public static Func<MonsterAI, Vector3, int, bool>? FeedTurn;

	/// <summary>
	/// GC_Tiere (Futtertröge): Ist dieser Behälter ein Futtertrog? Tröge sind keine Kisten zum Verbinden, für das Gebäude-Menü oder das
	/// Automatik-Schloss (GcWard.IsPlayerChest). Ohne GC_Tiere (Futtertröge) gibt es keine Tröge.
	/// </summary>
	public static Func<Container, bool>? IsFeedTrough;

	public static bool IsTrough(Container? container)
	{
		try
		{
			return container != null && IsFeedTrough != null && IsFeedTrough(container);
		}
		catch
		{
			return false;
		}
	}

	public static void CreditTroughFeeder(Tameable tame, long session, long playerId, float skill)
	{
		try
		{
			TroughFed?.Invoke(tame, session, playerId, skill);
		}
		catch
		{
			// ohne Fütterer weiter: das Tier hat trotzdem gefressen
		}
	}

	public static float GetCareSkill(long session)
	{
		try
		{
			return CareSkillOfSession != null ? CareSkillOfSession(session) : -1f;
		}
		catch
		{
			return -1f;
		}
	}

	public static IEnumerable<string> GetSpeciesFoods()
	{
		try
		{
			return SpeciesFoods != null ? new List<string>(SpeciesFoods()) : new List<string>();
		}
		catch
		{
			return new List<string>();
		}
	}

	public static ICollection<string>? GetGrazeFoods(Character animal)
	{
		try
		{
			return GrazeFoods?.Invoke(animal);
		}
		catch
		{
			return null;
		}
	}

	public static bool HasGrazeTarget(BaseAI ai)
	{
		try
		{
			return GrazeTarget != null && GrazeTarget(ai);
		}
		catch
		{
			return false;
		}
	}

	public static float GetFeedRangeFactor(MonsterAI ai)
	{
		try
		{
			return FeedRangeFactor != null ? Mathf.Max(1f, FeedRangeFactor(ai)) : 1f;
		}
		catch
		{
			return 1f;
		}
	}

	public static bool MayFeedAt(MonsterAI ai, Vector3 place, int pieces)
	{
		try
		{
			return FeedTurn == null || FeedTurn(ai, place, pieces);
		}
		catch
		{
			return true;
		}
	}

	// ------------------------------------------------------------------ Tiere → Seelenstein (Besitzer)

	/// <summary>GC_Tiere: Meldung, wenn dieses Tier (ZDO) dem eigenen Spieler nicht gehört; null = er darf es benutzen.</summary>
	public static Func<ZDO, string?>? AnimalRefusal;

	/// <summary>GC_Tiere: Ein Spieler hat dieses Tier (ZDO) aus einem Stein beschworen.</summary>
	public static Action<ZDO, Player>? AnimalSummoned;

	/// <summary>GC_Tiere: Darf dieser Spieler das Tier (ZDO) benutzen (eigenes, Gilde, herrenlos)?</summary>
	public static Func<Player, ZDO, bool>? AnimalAllowed;

	public static bool MayUseAnimal(Player player, ZDO zdo)
	{
		try
		{
			return AnimalAllowed?.Invoke(player, zdo) ?? true;
		}
		catch
		{
			return true;
		}
	}

	/// <summary>Ein Gegenstand wurde absichtlich vernichtet (GC_Vernichten): GC_Seelenstein lässt das Tier des Steins sterben.</summary>
	public static Action<ItemDrop.ItemData>? ItemDestroyed;

	/// <summary>GC_Seelenstein: Warnung, bevor dieser Gegenstand vernichtet wird; null = keine.</summary>
	public static Func<ItemDrop.ItemData, string?>? DestroyWarning;

	public static void TellItemDestroyed(ItemDrop.ItemData item)
	{
		try
		{
			ItemDestroyed?.Invoke(item);
		}
		catch
		{
			// der Gegenstand ist trotzdem weg
		}
	}

	public static string? GetDestroyWarning(ItemDrop.ItemData item)
	{
		try
		{
			return DestroyWarning?.Invoke(item);
		}
		catch
		{
			return null;
		}
	}

	public static string? GetAnimalRefusal(ZDO zdo)
	{
		try
		{
			return AnimalRefusal?.Invoke(zdo);
		}
		catch
		{
			return null;
		}
	}

	public static void TellAnimalSummoned(ZDO zdo, Player player)
	{
		try
		{
			AnimalSummoned?.Invoke(zdo, player);
		}
		catch
		{
			// ohne Besitzer weiter
		}
	}

	// ------------------------------------------------------------------ Schlösser → Kisten (Gebäude-Menü)

	/// <summary>
	/// Rotes Schloss: Solange dieser Zähler über 0 liegt, zählen, suchen und entnehmen Inventare nach Namen ohne rot
	/// fixierte Items (GC_Schloesser). Andere Mods erhöhen ihn für eigene Vorgänge, z. B. das Gebäude-Menü.
	/// </summary>
	public static int RedCraft;

	public static void Leave(ref int depth) => depth = Math.Max(0, depth - 1);

	/// <summary>Menge ohne rot fixierte Items (ohne GC_Schloesser einfach die Menge).</summary>
	public static int CountUsable(Inventory inventory, string name)
	{
		RedCraft++;
		try
		{
			return inventory.CountItems(name);
		}
		finally
		{
			Leave(ref RedCraft);
		}
	}
}
