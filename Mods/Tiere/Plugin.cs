using BepInEx;
using GC.Shared;
using HarmonyLib;
using UnityEngine;

namespace GC.Server.ModTiere;

/// <summary>
/// GC_Tiere (Gorduan), Stufe 5 „GC“: Tierleinen (Leine in der Hand: E an und ab, Linksklick hin, Rechtsklick angreifen),
/// vier Tierpfeifen, der Skill Tierpflege, Tier-Erfahrung, Zucht-Stufen, Jungtiere an der Leine und mit EpicLoot
/// verzauberbare Leinen, Pfeifen und Sättel. Früher Teil von GC_Server. Seit 13.11.2026 auch die Futtertröge (klein, mittel,
/// groß; Ordner Futtertrog, vorher eigene Mod GC_Futtertrog).
/// Läuft allein. Mit GC_Tierarten kommen Höchststufen je Art, weitere zähmbare Tiere und Bärensättel dazu, mit
/// GC_WalkuerenTransport die Walkürenpfeife.
/// </summary>
public partial class Plugin : BaseUnityPlugin
{
	internal static GcModule Module = null!;

	private void Awake()
	{
		Module = GcKern.Register(this, Logger, GcMod.Info);
		GC.Server.ServerPlugin.Log = Logger;
		GC.Server.ServerPlugin.Module = Module;
		Harmony harmony = new(GcMod.Guid);
		Leash.Care.Init(Config); // vor den Leinen-Items: sie bekommen den Skill Tierpflege
		Leash.Owners.Init(Config); // Besitzer der Tiere (Gorduan, 30.12.2026)
		Leash.Saddles.Init(Config); // Sättel als EpicLoot-Items (Valheims und die aus GC_Tierarten)
		// Futtertröge (Gorduan, 13.11.2026: „das alles gehört zur Tierpflege-Mod“, vorher eigene Mod GC_Futtertrog): vor PatchAll binden,
		// die Trog-Patches lesen ihre Einstellungen
		Futtertrog.Troughs.Init(Config, Logger);
		// nur die Patches dieser Mod (alle Mods des Pakets in einer DLL). Vor Leash.Plugin.Init (Review 27.10.2026): Dort hängt
		// sich LeashMagic an EpicLoot; ginge dabei etwas schief, fehlten sonst alle Patches. Die Patches lesen ihre Einstellungen
		// erst im Spiel; einzige Patch-Klasse mit TargetMethods ist TroughResizePatch (beide Inventory.Load, ohne Einstellungen).
		GcMod.PatchAll(harmony);
		Futtertrog.VPlus.Apply(harmony); // ValheimPlus nimmt nie aus Trögen (Review 10.11.2026)
		GcHooks.IsFeedTrough = Futtertrog.Trough.Is; // GC_Kisten: Tröge lassen sich nicht verbinden (GcWard.IsPlayerChest)
		Leash.Plugin.Init(Config, harmony);
		Module.TakeOverOldSettings();
		Module.IsOn = () => Leash.Plugin.On || Leash.Care.Enabled.Value; // Boss-Fortschritt: Tiere 5 %
		// Futtertröge (über den Kern, wie vor der Zusammenlegung): Futter aus dem Trog zählt wie hingeworfenes, wer es hineinlegte,
		// ist der Fütterer
		GcHooks.TroughFed = (tame, session, playerId, skill) => Leash.Care.Fed(tame, session != 0L ? session : Leash.Care.SessionOfPlayer(playerId), playerId, skill);
		GcHooks.CareSkillOfSession = session => Leash.Care.SkillOfSession(session);
		Module.MenuGroup(key => GcLoc.Get("gcsv_" + key))
			.Main("leash", Leash.Plugin.Enabled)
			.Sub("leash_slip", Leash.Plugin.SlipDistance, 1, " m")
			.Sub("leash_interval", Leash.Plugin.CheckInterval, 0.25, " s")
			.Sub("leash_durability", Leash.Plugin.DurabilityStep, 5)
			.Sub("leash_portal", Leash.Plugin.PortalTravel)
			.Sub("leash_portal_cost", Leash.Plugin.PortalCost)
			.Sub("leash_chase", Leash.Plugin.ChaseDistance, 1, " m")
			.Sub("leash_cmd_level", Leash.Plugin.CommandMinLevel, 1)
			.Sub("leash_cmd_cooldown", Leash.Plugin.CommandCooldown, 5, " s")
			.Sub("leash_loki", Leash.Plugin.IllusionCooldown, 10, " s")
			.Sub("leash_whistles", Leash.Plugin.WhistlesEnabled)
			.Main("care", Leash.Care.Enabled)
			.Sub("care_radius", Leash.Care.Radius, 5, " m")
			.Sub("care_feed", Leash.Care.FeedXp, 0.5f)
			.Sub("care_feed_cd", Leash.Care.FeedCooldown, 10, " s")
			.Sub("care_pet", Leash.Care.PetXp, 0.5f)
			.Sub("care_pet_cd", Leash.Care.PetCooldown, 60, " s")
			.Sub("care_tame", Leash.Care.TameXp, 2.5f)
			.Sub("care_breed", Leash.Care.BreedXp, 2.5f)
			.Sub("care_kill", Leash.Care.KillXp, 1)
			.Sub("care_delay", Leash.Care.FollowDelay, 0.5, " s")
			.Sub("care_delay_level", Leash.Care.FollowDelayLevel, 5)
			.Sub("care_xp", Leash.Care.AnimalXp)
			.Sub("care_xp_factor", Leash.Care.AnimalXpFactor, 0.1, " ×")
			.Sub("care_xp_kill", Leash.Care.AnimalKillXp, 1)
			.Main("owner", Leash.Owners.Enabled)
			.Main("ride", Leash.RideCombat.Enabled) // Gorduan, 02.11.2026: Angriffe beim Reiten, A/D dreht, Bär wendiger
			.Sub("ride_stamina", Leash.RideCombat.LightStamina, 1)
			.Sub("ride_stamina_heavy", Leash.RideCombat.HeavyStamina, 1)
			.Sub("ride_bear_speed", Leash.RideCombat.AgileSpeed, 5, " %")
			.Sub("ride_bear_turn", Leash.RideCombat.AgileTurn, 0.5, " ×");
		// Futtertröge als zweite Gruppe von GC_Tiere, Überschrift „Futtertröge“ (gck_mod_futtertrog), Texte gcft_t_<key>
		Module.MenuGroup(key => GcLoc.Get("gcft_" + key), "gck_mod_futtertrog")
			.Main("enabled", Futtertrog.Troughs.Enabled)
			.Sub("sizematch", Futtertrog.Troughs.SizeMatch)
			.Sub("search", Futtertrog.Troughs.SearchFactor, 0.25, " ×")
			.Sub("refill", Futtertrog.Troughs.RefillEnabled)
			.Sub("refillrange", Futtertrog.Troughs.RefillRange, 1, " m")
			.Sub("keepone", Futtertrog.Troughs.KeepOne);
	}

	private void Update()
	{
		// Futtertröge: Nachfüllen und Aufräumen beim Spieler und auf dem dedizierten Server (dort besitzt der Server die Zonen um
		// den Weltmittelpunkt dauerhaft, SDK: Valheim-Fallen)
		Module.Guard("Futtertrog", Futtertrog.Troughs.Tick);
		Module.Guard("Tierbesitzer", Leash.AnimalRegister.Tick); // Liste „Spieler → Tiere“ auf dem Server
		if (Gc.IsHeadless)
		{
			return;
		}
		Module.Guard("Tierleinen", Leash.Plugin.Update);
	}
}
