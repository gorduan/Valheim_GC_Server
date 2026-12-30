using BepInEx;
using GC.Shared;
using HarmonyLib;

namespace GC.Server.ModSeelenstein;

/// <summary>
/// GC_Seelenstein (Gorduan), Stufe 5: der Seelenstein (Gorduan, 07.11.2026: „ein Item, welches wie ein Pokéball funktioniert …
/// der Seelenstein kann gezähmte Tiere aufnehmen und beschwören, ein Seelenstein kann nur ein Tier beinhalten und ist an ein
/// Tier gebunden“). Item, Rezept und Tooltip in <see cref="Souls.SoulStones"/>, Einfangen und Beschwören in
/// <see cref="Souls.SoulActions"/>, Rückkehr der Seele nach dem Tod über <see cref="Souls.SoulRegistry"/>. Stufe, Seite und
/// Abhängigkeiten stehen in der .csproj.
/// </summary>
public partial class Plugin : BaseUnityPlugin
{
	internal static GcModule Module = null!;

	private void Awake()
	{
		Module = GcKern.Register(this, Logger, GcMod.Info);
		AddLocalization();
		Souls.SoulStones.Init(Config, Logger);
		Module.TakeOverOldSettings();
		Module.IsOn = () => Souls.SoulStones.Enabled.Value;
		Harmony harmony = new(GcMod.Guid);
		GcMod.PatchAll(harmony); // nur die Patches dieser Mod (alle Mods des Pakets in einer DLL)
		Souls.SoulMagic.Init(harmony); // nur mit EpicLoot (Gorduan, 07.11.2026: Verzauberungen in allen Seltenheiten)
		Souls.SoulEnd.Init(harmony); // Stein und Tier teilen ihr Schicksal (Gorduan, 30.12.2026)
		AddEffectLocalization();
		Module.MenuGroup(key => GcLoc.Get("gcsl_" + key))
			.Main("enabled", Souls.SoulStones.Enabled)
			.Sub("rest1", Souls.SoulStones.RestMinutes[0], 1, " min") // Gorduan, 07.11.2026: Ruhezeit nach dem Tod, mit Aufwertungen bis 5 min
			.Sub("rest2", Souls.SoulStones.RestMinutes[1], 1, " min")
			.Sub("rest3", Souls.SoulStones.RestMinutes[2], 1, " min")
			.Sub("rest4", Souls.SoulStones.RestMinutes[3], 1, " min")
			.Sub("capturerange", Souls.SoulStones.CaptureRange, 1, " m")
			.Sub("summonrange", Souls.SoulStones.SummonRange, 1, " m")
			.Sub("recallrange", Souls.SoulStones.RecallRange, 5, " m");
	}

	/// <summary>Alle 10 s die Heilung beschworener Tiere (EpicLoot „Heilende Seele“), beim Besitzer.</summary>
	private void Update()
	{
		Module.Guard("Seelenstein", Souls.SoulBonusPatches.Tick);
	}

	private static void AddLocalization() => AddKeys(new[] { "gcsl_item", "gcsl_item_desc" });

	private static void AddEffectLocalization()
	{
		if (Souls.SoulMagic.Available)
		{
			AddKeys(Souls.SoulMagic.LocalizationKeys());
		}
	}

	/// <summary>Valheim-Texte ($-Schlüssel) für Item und EpicLoot-Effekte, in allen Sprachen der Mod.</summary>
	private static void AddKeys(System.Collections.Generic.IEnumerable<string> keys)
	{
		Jotunn.Entities.CustomLocalization localization = Jotunn.Managers.LocalizationManager.Instance.GetLocalization();
		foreach (string key in keys)
		{
			foreach (System.Collections.Generic.KeyValuePair<string, string> pair in GcLoc.AllLanguages(key))
			{
				localization.AddTranslation(pair.Key, key, pair.Value);
			}
		}
	}
}
