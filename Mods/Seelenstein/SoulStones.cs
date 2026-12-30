using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using BepInEx.Logging;
using GC.Shared;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using UnityEngine;

namespace GC.Server.Souls;

/// <summary>
/// Der Seelenstein als Item (Gorduan, 07.11.2026). Rezept am Galdr-Tisch: Material der Nebellande (1 Schwarzer Kern, 5 Verfeinertes
/// Eitr) und je ein Boss-Stück der Biome davor (Hartes Geweih, Sumpfiger Schlüssel, Wünschelrute, Drachenträne, Zwiespältiger
/// Geist; Gorduan: „das Wertvollste aus jedem Biom davor und nicht günstig“). Drei Stufen wie Valheims Galdr-Ausrüstung: Stufe 2 am
/// Runentisch, Stufe 3 an den Unvergänglichen Kerzen (Gorduan: „Nebelregion-Aufwertungen“), Stufe 4 (Gorduan, 30.12.2026) mit beiden,
/// je +1 Schwarzer Kern und +5 Eitr. Je Stufe kürzer die Ruhezeit der Seele nach dem Tod des Tiers (10, 8, 6, 5 Minuten
/// Weltzeit), mit EpicLoot nie unter 60 Sekunden.
///
/// Zustand im Item (m_customData): Seelen-ID (gebunden), das Tier als Valheim-Datenpaket (ZDO.Serialize, Base64), „draußen“,
/// seit wann es im Stein ruht, bis wann die Seele nach dem Tod ruht, Anzeige (Name, Sterne, Stufe aus GC_Tiere).
/// In der Hand wie die Leine (Einhand ohne Schaden): Tasten in <see cref="SoulActions"/>.
/// </summary>
internal static class SoulStones
{
	internal const string PrefabName = "GC_SoulStone";
	internal const string ItemName = "$gcsl_item";
	internal const int MaxQuality = 4;
	/// <summary>Gorduan, 30.12.2026: the soul never rests less than this, whatever the enchantment.</summary>
	internal const double ShortestRest = 60.0;

	internal const string SoulKey = "gc_soul";          // Seelen-ID: der Stein gehört für immer zu diesem Tier
	/// <summary>
	/// Secret of the stone; the soul ID is its hash. Everybody can read the ID in the animal, only the stone knows the secret:
	/// proof that a stone was destroyed (SoulEnd). Stones bound before get one at the next capture.
	/// </summary>
	internal const string SecretKey = "gc_soul_secret";
	internal const string DataKey = "gc_soul_data";     // das Tier (im Stein; draußen die Seele für die Rückkehr nach dem Tod)
	internal const string OutKey = "gc_soul_out";       // "1": das Tier ist beschworen
	internal const string SinceKey = "gc_soul_since";   // Weltzeit (Ticks): im Stein seit wann die Zeit des Tiers stillsteht, draußen seit wann es beschworen ist
	internal const string WorldKey = "gc_soul_world";   // UID of the world the animal was summoned in (Codex review 30.12.2026)
	internal const string TakenKey = "gc_soul_taken";   // Weltzeit (Ticks), zu der das Datenpaket entstand (Einfangen oder Tod)
	internal const string RestKey = "gc_soul_rest";     // Weltzeit (Ticks), bis zu der die Seele nach dem Tod ruht
	internal const string DeadKey = "gc_soul_dead";     // "1": das Tier ist gestorben, beim nächsten Beschwören volles Leben
	internal const string NameKey = "gc_soul_name";     // Name oder Art ($enemy_wolf), zum Anzeigen
	internal const string StarsKey = "gc_soul_stars";
	internal const string CareKey = "gc_soul_care";     // „Lvl X“ aus GC_Tiere (Zucht und Erfahrung), 0 ohne

	internal static ConfigEntry<bool> Enabled = null!;
	internal static readonly ConfigEntry<float>[] RestMinutes = new ConfigEntry<float>[MaxQuality];
	internal static ConfigEntry<float> CaptureRange = null!;
	internal static ConfigEntry<float> SummonRange = null!;
	internal static ConfigEntry<float> RecallRange = null!;
	internal static ManualLogSource Log = null!;

	private static CustomItem? item;

	internal static bool On => Enabled.Value && ModSeelenstein.Plugin.Module.Allowed;

	internal static void Init(ConfigFile config, ManualLogSource log)
	{
		Log = log;
		const string section = "1 - Soul stone";
		Enabled = Gc.BindSynced(config, section, "Enabled", true, "Gorduan, 07.11.2026: Seelensteine herstellbar und nutzbar. Aus: nicht mehr herstellbar, Tiere bleiben in ihren Steinen, beschworene Tiere bleiben, wo sie sind.");
		float[] rest = { 10f, 8f, 6f, 5f };
		for (int i = 0; i < MaxQuality; i++)
		{
			RestMinutes[i] = Gc.BindSynced(config, section, "RestMinutesLevel" + (i + 1), rest[i], $"Minuten Weltzeit, die die Seele eines gestorbenen Tiers in einem Stein der Stufe {i + 1} ruht, bevor es sich wieder beschwören lässt (Gorduan, 30.12.2026: höchstens 10 Minuten, mit Aufwertungen bis 5, verzaubert nie unter 60 Sekunden).", new AcceptableValueRange<float>(1f, 10f));
		}
		CaptureRange = Gc.BindSynced(config, section, "CaptureRange", 10f, "So weit (Meter) darf ein Tier zum Einfangen und Zurückholen per Linksklick weg sein.", new AcceptableValueRange<float>(2f, 30f));
		SummonRange = Gc.BindSynced(config, section, "SummonRange", 30f, "So weit (Meter) beschwört der Stein ein Tier dorthin, wohin du schaust.", new AcceptableValueRange<float>(5f, 60f));
		RecallRange = Gc.BindSynced(config, section, "RecallRange", 50f, "So weit (Meter) holt Rechtsklick das Tier des Steins zurück, auch ohne es anzusehen.", new AcceptableValueRange<float>(10f, 100f));
		Enabled.SettingChanged += (_, _) => ApplyRecipe();
		PrefabManager.OnVanillaPrefabsAvailable += Create;
	}

	// ------------------------------------------------------------------ Zustand

	internal static bool IsStone(ItemDrop.ItemData? stone) => stone?.m_shared != null && stone.m_shared.m_name == ItemName;

	/// <summary>Der Seelenstein in der Hand des Spielers (rechte Hand), sonst null.</summary>
	internal static ItemDrop.ItemData? Held(Player? player)
	{
		if (!On || player == null)
		{
			return null;
		}
		ItemDrop.ItemData? held = player.GetRightItem();
		return IsStone(held) ? held : null;
	}

	internal static string? Soul(ItemDrop.ItemData stone) => stone.m_customData.TryGetValue(SoulKey, out string id) && id.Length > 0 ? id : null;

	internal static string HashOf(string secret)
	{
		using System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create();
		return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(secret))).Replace("-", "").ToLowerInvariant();
	}

	internal static bool IsOut(ItemDrop.ItemData stone) => stone.m_customData.ContainsKey(OutKey);

	/// <summary>Das Tier ruht im Stein (gebunden, Datenpaket da, nicht beschworen).</summary>
	internal static bool HoldsAnimal(ItemDrop.ItemData stone) => Soul(stone) != null && stone.m_customData.ContainsKey(DataKey) && !IsOut(stone);

	internal static long Long(ItemDrop.ItemData stone, string key) =>
		stone.m_customData.TryGetValue(key, out string text) && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : 0L;

	internal static void SetLong(ItemDrop.ItemData stone, string key, long value) => stone.m_customData[key] = value.ToString(CultureInfo.InvariantCulture);

	/// <summary>
	/// Ruhezeit nach dem Tod in Sekunden für diese Stufe, mit „Ruhezeit der Seele“ (EpicLoot) nie unter 60 Sekunden.
	/// </summary>
	internal static double RestSeconds(ItemDrop.ItemData stone, int quality)
	{
		double full = RestMinutes[Mathf.Clamp(quality, 1, MaxQuality) - 1].Value * 60.0;
		return Math.Max(ShortestRest, full * (1.0 - SoulMagic.Of(stone).Rest / 100.0));
	}

	/// <summary>Sekunden, die die Seele noch ruht (0 = bereit).</summary>
	internal static double RestLeft(ItemDrop.ItemData stone)
	{
		long until = Long(stone, RestKey);
		if (until == 0L || ZNet.instance == null)
		{
			return 0.0;
		}
		double left = (new DateTime(until) - ZNet.instance.GetTime()).TotalSeconds;
		if (left <= 0.0)
		{
			stone.m_customData.Remove(RestKey);
			return 0.0;
		}
		return left;
	}

	internal static string Clock(double seconds)
	{
		int total = Mathf.Max(0, Mathf.CeilToInt((float)seconds));
		return total >= 3600 ? $"{total / 3600}:{total / 60 % 60:00}:{total % 60:00}" : $"{total / 60}:{total % 60:00}";
	}

	/// <summary>Anzeige des Tiers: Name, Sterne, „Lvl X“.</summary>
	internal static string AnimalText(ItemDrop.ItemData stone)
	{
		string name = stone.m_customData.TryGetValue(NameKey, out string n) ? Localization.instance.Localize(n) : "?";
		int stars = (int)Long(stone, StarsKey);
		long care = Long(stone, CareKey);
		string text = name;
		if (stars > 0)
		{
			text += " " + new string('★', Mathf.Min(stars, 15));
		}
		if (care > 0)
		{
			text += " (Lvl " + care + ")";
		}
		return text;
	}

	// ------------------------------------------------------------------ Item

	private static void Create()
	{
		PrefabManager.OnVanillaPrefabsAvailable -= Create;
		SoulRegistry.CreatePrefab(); // Weltobjekt der Seelen-Liste, auch auf dem Server
		if (PrefabManager.Instance.GetPrefab("BlackCore") == null)
		{
			Log.LogError("Schwarzer Kern (BlackCore) fehlt: Seelensteine werden nicht erstellt.");
			return;
		}
		ItemConfig config = new()
		{
			Name = ItemName,
			Description = "$gcsl_item_desc",
			CraftingStation = CraftingStations.GaldrTable,
			MinStationLevel = 1,
			Weight = 1f,
			Requirements = new[]
			{
				// Nebellande, je Aufwertung mehr (Valheims Rezept: Menge + (Stufe − 1) × je Stufe)
				new RequirementConfig("BlackCore", 1, 1, true),
				new RequirementConfig("Eitr", 5, 5, true),
				// je ein Boss-Stück der Biome davor, nur beim Herstellen
				new RequirementConfig("HardAntler", 1, 0, true),
				new RequirementConfig("CryptKey", 1, 0, true),
				new RequirementConfig("Wishbone", 1, 0, true),
				new RequirementConfig("DragonTear", 1, 0, true),
				new RequirementConfig("YagluthDrop", 1, 0, true),
			},
		};
		config.StackSize = 1;
		CustomItem custom = new(PrefabName, "BlackCore", config);
		ItemDrop.ItemData.SharedData shared = custom.ItemDrop.m_itemData.m_shared;
		shared.m_name = ItemName;
		shared.m_description = "$gcsl_item_desc";
		MakeHand(shared);
		shared.m_maxStackSize = 1;
		shared.m_maxQuality = MaxQuality;
		shared.m_useDurability = false;
		shared.m_canBeReparied = false;
		shared.m_teleportable = true; // Gorduan, 07.11.2026: mit Tier darin durch Portale
		shared.m_value = 0;
		shared.m_weight = 1f;
		SoulModel.Dress(custom.ItemDrop.gameObject);
		Sprite? icon = SoulModel.Icon(custom.ItemDrop.gameObject);
		if (icon != null)
		{
			shared.m_icons = new[] { icon }; // eigenes Symbol: sonst sähe er im Inventar aus wie der Schwarze Kern
		}
		if (!ItemManager.Instance.AddItem(custom))
		{
			Log.LogError("Seelenstein konnte nicht registriert werden.");
			return;
		}
		item = custom;
		ApplyRecipe();
		Log.LogInfo("Seelenstein angelegt (Galdr-Tisch, vier Stufen).");
	}

	internal static void ApplyRecipe()
	{
		if (item?.Recipe?.Recipe != null)
		{
			item.Recipe.Recipe.m_enabled = On; // aus: nicht mehr herstellbar, vorhandene Steine bleiben
		}
	}

	/// <summary>Einhandgegenstand ohne Schaden, Block und Ausdauer, wie die Leine von GC_Tiere.</summary>
	private static void MakeHand(ItemDrop.ItemData.SharedData shared)
	{
		shared.m_itemType = ItemDrop.ItemData.ItemType.OneHandedWeapon;
		shared.m_animationState = ItemDrop.ItemData.AnimationState.OneHanded;
		shared.m_skillType = Skills.SkillType.Unarmed;
		shared.m_damages = new HitData.DamageTypes();
		shared.m_damagesPerLevel = new HitData.DamageTypes();
		shared.m_blockPower = 0f;
		shared.m_blockPowerPerLevel = 0f;
		shared.m_deflectionForce = 0f;
		shared.m_deflectionForcePerLevel = 0f;
		shared.m_timedBlockBonus = 1f;
		shared.m_perfectBlockAdrenaline = 0f;
		shared.m_attackForce = 0f;
		shared.m_backstabBonus = 1f;
		shared.m_equipDuration = 0.3f;
		shared.m_destroyBroken = false;
		shared.m_durabilityDrain = 0f;
		shared.m_useDurabilityDrain = 0f;
		if (shared.m_attack != null)
		{
			shared.m_attack.m_attackStamina = 0f;
		}
		if (shared.m_secondaryAttack != null)
		{
			shared.m_secondaryAttack.m_attackStamina = 0f;
		}
	}
}

/// <summary>The galdr table has only two extensions (station level 3): level 4 of the stone needs both, not a third one.</summary>
[HarmonyPatch(typeof(Recipe), nameof(Recipe.GetRequiredStationLevel))]
internal static class SoulStationLevelPatch
{
	private static void Postfix(Recipe __instance, ref int __result)
	{
		if (__result > 3 && __instance.m_item != null && SoulStones.IsStone(__instance.m_item.m_itemData))
		{
			__result = 3;
		}
	}
}

/// <summary>
/// Review 07.11.2026: Beim Aufwerten legt Valheim ein neues Item an (InventoryGui.DoCrafting: altes entfernen, neues an
/// denselben Platz) und verliert dabei m_customData, also das Tier im Stein oder die Bindung an ein Tier draußen. Alle
/// Zusatzdaten des alten Steins kommen auf den neuen (nur fehlende, falls eine andere Mod wie EpicLoot sie schon übertragen
/// hat), wie bei den Leinen von GC_Tiere.
/// </summary>
[HarmonyPatch(typeof(InventoryGui), "DoCrafting")]
internal static class SoulUpgradeKeepDataPatch
{
	internal struct State
	{
		public bool Active;
		public Vector2i Position;
		public ItemDrop.ItemData? Old;
		public Dictionary<string, string>? Data;
		public HashSet<ItemDrop.ItemData>? Before;
	}

	private static void Prefix(InventoryGui __instance, Player player, out State __state)
	{
		__state = default;
		ItemDrop.ItemData? old = __instance.m_craftUpgradeItem;
		if (old == null || player == null || old.m_customData == null || old.m_customData.Count == 0 || !SoulStones.IsStone(old)
			|| !player.GetInventory().ContainsItem(old))
		{
			return; // nicht (mehr) im Inventar: Valheim bricht das Aufwerten ab
		}
		__state.Active = true;
		__state.Position = old.m_gridPos;
		__state.Old = old;
		__state.Data = new Dictionary<string, string>(old.m_customData);
		__state.Before = new HashSet<ItemDrop.ItemData>(player.GetInventory().GetAllItems());
	}

	private static void Postfix(Player player, State __state)
	{
		if (!__state.Active || __state.Data == null || __state.Old == null || player == null)
		{
			return;
		}
		Inventory inventory = player.GetInventory();
		if (inventory.ContainsItem(__state.Old))
		{
			return; // nicht aufgewertet (z. B. Zutaten fehlten): der alte Stein ist noch da
		}
		ItemDrop.ItemData? upgraded = inventory.GetItemAt(__state.Position.x, __state.Position.y);
		if (upgraded == null || ReferenceEquals(upgraded, __state.Old) || !SoulStones.IsStone(upgraded) || __state.Before?.Contains(upgraded) == true)
		{
			// nicht am alten Platz: der neue Stein, der vorher nicht im Inventar war
			upgraded = inventory.GetAllItems().Find(i => SoulStones.IsStone(i) && __state.Before?.Contains(i) != true);
		}
		if (upgraded == null)
		{
			SoulStones.Log.LogWarning("Seelenstein: aufgewerteten Stein nicht gefunden, Tier-Daten nicht übertragen.");
			return;
		}
		foreach (KeyValuePair<string, string> entry in __state.Data)
		{
			if (!upgraded.m_customData.ContainsKey(entry.Key))
			{
				upgraded.m_customData[entry.Key] = entry.Value;
			}
		}
		inventory.Changed();
	}
}

/// <summary>
/// Tooltip (Gorduan, 31.10.2026: aufs Minimum): ein Satz zur Bedienung steht in der Beschreibung, darunter das Tier und sein
/// Zustand, die Ruhezeit nach dem Tod für diese Stufe.
/// </summary>
[HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip), new Type[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) })]
internal static class SoulTooltipPatch
{
	private static void Postfix(ItemDrop.ItemData item, int qualityLevel, ref string __result)
	{
		if (!SoulStones.IsStone(item))
		{
			return;
		}
		SoulActions.CheckReturn(item);
		if (SoulStones.Soul(item) == null)
		{
			__result += "\n" + GcLoc.Get("gcsl_tip_empty");
		}
		else
		{
			bool lost = SoulStones.IsOut(item) && SoulRegistry.Known.TryGetValue(SoulStones.Soul(item)!, out SoulRegistry.Death death) && death.Final;
			string state = lost ? GcLoc.Get("gcsl_tip_lost") : SoulStones.RestLeft(item) > 0.0 ? GcLoc.Get("gcsl_tip_resting", SoulStones.Clock(SoulStones.RestLeft(item)))
				: SoulStones.IsOut(item) ? GcLoc.Get("gcsl_tip_out") : GcLoc.Get("gcsl_tip_inside");
			__result += "\n" + GcLoc.Get("gcsl_tip_animal", SoulStones.AnimalText(item), state);
		}
		int quality = Mathf.Clamp(qualityLevel, 1, SoulStones.MaxQuality);
		__result += "\n" + GcLoc.Get("gcsl_tip_rest", (SoulStones.RestSeconds(item, quality) / 60.0).ToString("0.#"));
	}
}
