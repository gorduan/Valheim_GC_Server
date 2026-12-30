using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx.Bootstrap;
using GC.Shared;
using HarmonyLib;
using UnityEngine;

namespace GC.Server.Souls;

/// <summary>Werte der EpicLoot-Effekte eines Steins (0 = keiner).</summary>
internal sealed class SoulBonus
{
	public float Rest;     // % kürzere Ruhezeit nach dem Tod
	public float Health;   // % mehr Leben des beschworenen Tiers
	public float Damage;   // % mehr Schaden
	public float Resist;   // % weniger Schaden
	public float Speed;    // % schneller
	public float Regen;    // % Leben alle 10 s
	public float Reach;    // m mehr Reichweite beim Beschwören und Zurückholen
	public float Shield;   // s halber Schaden nach dem Beschwören
	public float Burst;    // Geistschaden an Gegnern um die Stelle des Erscheinens

	internal static readonly SoulBonus None = new();
}

/// <summary>
/// EpicLoot für Seelensteine (Gorduan, 07.11.2026: „außerdem gibt es EpicLoot-Verzauberungen in allen Seltenheitsstufen für die
/// Seelensteine“). Nur mit EpicLoot, über seine öffentliche Schnittstelle wie die Leinen von GC_Tiere (EpicLoot.API, JSON):
///  * neun eigene Effekte mit der Bedingung GC_IsSoulStone, würfelbar von Magisch bis Uralt (Seelenschild ab Selten,
///    Seelenstoß ab Episch), Werte im Maß der Leinen-Effekte;
///  * der Stein darf magisch werden, bekommt aber nur diese Effekte: Als Einhand-Item hielte EpicLoot ihn sonst für eine Waffe
///    (zwei Sperren wie bei den Leinen: beim Würfeln und Verzaubern, und wo EpicLoot Bedingungen direkt prüft).
/// Die Werte stehen beim Beschwören am Tier (ZDO) und wirken über die Haken in <see cref="SoulBonusPatches"/>.
/// </summary>
internal static class SoulMagic
{
	internal const string EpicLootGuid = "randyknapp.mods.epicloot";
	private const string MagicKey = "randyknapp.mods.epicloot#EpicLoot.MagicItemComponent";
	internal const string Requirement = "GC_IsSoulStone";
	private const string Prefix = "GC_Soul";

	private static readonly string[] FromRare = { "Rare", "Epic", "Legendary", "Mythic", "Ancient" };
	private static readonly string[] FromEpic = { "Epic", "Legendary", "Mythic", "Ancient" };

	private sealed class Effect
	{
		public string Type = "";
		public string Key = "";
		public float Increment = 1f;
		public float[] Values = Array.Empty<float>(); // Magisch … Uralt, je von–bis
		public string[]? Rarities;
		public float Weight = 1f;
	}

	private static Effect E(string type, string key, float increment, float[] values, string[]? rarities = null, float weight = 1f) =>
		new() { Type = type, Key = key, Increment = increment, Values = values, Rarities = rarities, Weight = weight };

	private static readonly Effect[] Effects =
	{
		E("GC_SoulRest", "rest", 5f, new float[] { 10, 20, 20, 30, 30, 40, 40, 55, 55, 65, 65, 80 }), // 80 % on level 4: 60 s (Gorduan, 30.12.2026)
		E("GC_SoulHealth", "health", 5f, new float[] { 5, 15, 10, 25, 20, 35, 30, 50, 45, 65, 60, 75 }),
		E("GC_SoulDamage", "damage", 5f, new float[] { 5, 15, 10, 25, 20, 35, 30, 50, 45, 65, 60, 75 }),
		E("GC_SoulResist", "resist", 1f, new float[] { 3, 5, 5, 10, 8, 15, 12, 20, 18, 25, 22, 30 }),
		E("GC_SoulSpeed", "speed", 5f, new float[] { 5, 10, 10, 15, 15, 25, 20, 35, 30, 45, 40, 60 }),
		E("GC_SoulRegen", "regen", 1f, new float[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 6, 6, 8 }),
		E("GC_SoulReach", "reach", 1f, new float[] { 2, 5, 4, 8, 6, 12, 10, 16, 14, 20, 18, 25 }),
		E("GC_SoulShield", "shield", 1f, new float[] { 3, 5, 3, 5, 4, 7, 5, 9, 6, 11, 8, 14 }, FromRare, 0.6f),
		E("GC_SoulBurst", "burst", 5f, new float[] { 20, 40, 20, 40, 20, 40, 40, 70, 70, 110, 100, 150 }, FromEpic, 0.5f),
	};

	internal static bool Available { get; private set; }

	private static Type? api;
	private static PropertyInfo? definitionType;
	private static FieldInfo? externalRequirements;
	private static readonly Dictionary<string, SoulBonus> Cache = new();
	private static readonly Regex EffectObject = new("\\{[^{}]*\"EffectType\"[^{}]*\\}", RegexOptions.Compiled);
	private static readonly Regex EffectType = new("\"EffectType\"\\s*:\\s*\"(?<v>[^\"]+)\"", RegexOptions.Compiled);
	private static readonly Regex EffectValue = new("\"EffectValue\"\\s*:\\s*(?<v>-?[0-9.]+(?:[eE][-+]?[0-9]+)?)", RegexOptions.Compiled);

	/// <summary>Text-Schlüssel der Effekte, die Valheim (für EpicLoots Tooltips) übersetzen muss.</summary>
	internal static IEnumerable<string> LocalizationKeys()
	{
		foreach (Effect effect in Effects)
		{
			yield return "gcsl_me_" + effect.Key;
			yield return "gcsl_me_" + effect.Key + "_desc";
		}
	}

	internal static void Init(Harmony harmony)
	{
		if (!Chainloader.PluginInfos.TryGetValue(EpicLootGuid, out BepInEx.PluginInfo info))
		{
			return; // ohne EpicLoot: Seelensteine ohne Verzauberung
		}
		string version = info?.Metadata?.Version?.ToString() ?? "?";
		try
		{
			api = AccessTools.TypeByName("EpicLoot.API");
			Type? core = AccessTools.TypeByName("EpicLoot.EpicLoot");
			MethodInfo? canBeMagic = core != null ? AccessTools.Method(core, "CanBeMagicItem", new[] { typeof(ItemDrop.ItemData) }) : null;
			if (api == null || canBeMagic == null)
			{
				SoulStones.Log.LogWarning($"Seelenstein: EpicLoot {version} gefunden, aber die Schnittstelle fehlt. Seelensteine bleiben ohne Verzauberung.");
				return;
			}
			harmony.Patch(canBeMagic, postfix: new HarmonyMethod(typeof(SoulMagic), nameof(CanBeMagicPostfix)));
			bool locked = Lock(harmony);
			Register();
			Available = true;
			SoulStones.Log.LogInfo($"Seelenstein: EpicLoot {version}, {Effects.Length} eigene Effekte" + (locked ? "." : "; Sperre gegen Waffen-Effekte unvollständig."));
		}
		catch (Exception e)
		{
			SoulStones.Log.LogWarning($"Seelenstein: EpicLoot-Anbindung nicht vollständig: {e.GetBaseException().Message}");
		}
	}

	/// <summary>Nur eigene Effekte am Stein: beim Würfeln und Verzaubern und bei direkter Bedingungsprüfung (Legendäre, Sockel).</summary>
	private static bool Lock(Harmony harmony)
	{
		MethodInfo? byDefinition = null;
		MethodInfo? byRequirements = null;
		Type? definition = AccessTools.TypeByName("EpicLoot.MagicItemEffectDefinition");
		Type? requirements = AccessTools.TypeByName("EpicLoot.MagicItemEffectRequirements");
		if (definition != null)
		{
			definitionType = AccessTools.Property(definition, "Type");
			foreach (MethodInfo method in definition.GetMethods(BindingFlags.Public | BindingFlags.Instance))
			{
				if (method.Name == "CheckRequirements" && method.ReturnType == typeof(bool) && method.GetParameters().Length > 0 && method.GetParameters()[0].Name == "itemData")
				{
					byDefinition = method;
				}
			}
		}
		if (requirements != null)
		{
			externalRequirements = AccessTools.Field(requirements, "ExternalRequirements");
			foreach (MethodInfo method in requirements.GetMethods(BindingFlags.Public | BindingFlags.Instance))
			{
				ParameterInfo[] parameters = method.GetParameters();
				if (method.Name == "CheckRequirements" && method.ReturnType == typeof(bool) && parameters.Length > 2 && parameters[0].Name == "itemData" && parameters[2].IsOut)
				{
					byRequirements = method;
				}
			}
		}
		bool ok = true;
		if (definitionType != null && byDefinition != null)
		{
			harmony.Patch(byDefinition, postfix: new HarmonyMethod(typeof(SoulMagic), nameof(DefinitionLockPostfix)));
		}
		else
		{
			ok = false;
		}
		if (externalRequirements != null && byRequirements != null)
		{
			harmony.Patch(byRequirements, postfix: new HarmonyMethod(typeof(SoulMagic), nameof(RequirementsLockPostfix)));
		}
		else
		{
			ok = false;
		}
		return ok;
	}

	private static void DefinitionLockPostfix(object __instance, ItemDrop.ItemData itemData, ref bool __result)
	{
		if (__result && SoulStones.IsStone(itemData) && definitionType?.GetValue(__instance) is string type && !type.StartsWith(Prefix, StringComparison.Ordinal))
		{
			__result = false;
		}
	}

	private static void RequirementsLockPostfix(object __instance, ItemDrop.ItemData itemData, ref bool __result)
	{
		if (!__result || !SoulStones.IsStone(itemData))
		{
			return;
		}
		if (externalRequirements?.GetValue(__instance) is List<string> list && list.Contains(Requirement))
		{
			return;
		}
		__result = false;
	}

	private static void CanBeMagicPostfix(ItemDrop.ItemData item, ref bool __result)
	{
		if (!__result && SoulStones.IsStone(item))
		{
			__result = true;
		}
	}

	private static object? Call(string method, params object[] args)
	{
		foreach (MethodInfo candidate in api!.GetMethods(BindingFlags.Public | BindingFlags.Static))
		{
			if (candidate.Name == method && candidate.GetParameters().Length == args.Length)
			{
				return candidate.Invoke(null, args);
			}
		}
		SoulStones.Log.LogWarning($"Seelenstein: EpicLoot.API.{method} fehlt.");
		return null;
	}

	private static void Register()
	{
		Func<ItemDrop.ItemData, object, string, bool, bool, bool, bool> isStone = (item, magicItem, effectType, lootRoll, augmentRoll, runeRoll) => SoulStones.IsStone(item);
		Call("RegisterMagicEffectRequirement", Requirement, isStone);
		foreach (Effect effect in Effects)
		{
			Call("AddMagicEffect", EffectJson(effect));
		}
	}

	private static string EffectJson(Effect effect)
	{
		string[] rarities = { "Magic", "Rare", "Epic", "Legendary", "Mythic", "Ancient" };
		StringBuilder sb = new();
		sb.Append("{\"Type\":\"").Append(effect.Type).Append("\",");
		sb.Append("\"DisplayText\":\"$gcsl_me_").Append(effect.Key).Append("\",");
		sb.Append("\"Description\":\"$gcsl_me_").Append(effect.Key).Append("_desc\",");
		sb.Append("\"Requirements\":{\"ExternalRequirements\":[\"").Append(Requirement).Append("\"]");
		if (effect.Rarities != null)
		{
			sb.Append(",\"AllowedRarities\":[");
			for (int i = 0; i < effect.Rarities.Length; i++)
			{
				sb.Append(i > 0 ? "," : "").Append('"').Append(effect.Rarities[i]).Append('"');
			}
			sb.Append(']');
		}
		sb.Append("},\"ValuesPerRarity\":{");
		for (int i = 0; i < 6; i++)
		{
			sb.Append(i > 0 ? "," : "").Append('"').Append(rarities[i]).Append("\":{\"MinValue\":").Append(Num(effect.Values[i * 2]))
				.Append(",\"MaxValue\":").Append(Num(effect.Values[i * 2 + 1])).Append(",\"Increment\":").Append(Num(effect.Increment)).Append('}');
		}
		sb.Append("},\"SelectionWeight\":").Append(Num(effect.Weight));
		sb.Append(",\"CanBeAugmented\":true,\"CanBeDisenchanted\":true,\"CanBeRunified\":true");
		sb.Append(",\"Comment\":\"GC_Server Seelenstein\"}");
		return sb.ToString();
	}

	private static string Num(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

	/// <summary>Effekte eines Steins aus EpicLoots Item-Daten (JSON in m_customData), zwischengespeichert je JSON-Text.</summary>
	internal static SoulBonus Of(ItemDrop.ItemData stone)
	{
		if (!Available || !stone.m_customData.TryGetValue(MagicKey, out string json) || json.Length == 0)
		{
			return SoulBonus.None;
		}
		if (Cache.TryGetValue(json, out SoulBonus cached))
		{
			return cached;
		}
		SoulBonus bonus = new();
		foreach (Match match in EffectObject.Matches(json))
		{
			Match type = EffectType.Match(match.Value);
			Match value = EffectValue.Match(match.Value);
			if (!type.Success || !value.Success || !float.TryParse(value.Groups["v"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
			{
				continue;
			}
			switch (type.Groups["v"].Value)
			{
				case "GC_SoulRest": bonus.Rest += v; break;
				case "GC_SoulHealth": bonus.Health += v; break;
				case "GC_SoulDamage": bonus.Damage += v; break;
				case "GC_SoulResist": bonus.Resist += v; break;
				case "GC_SoulSpeed": bonus.Speed += v; break;
				case "GC_SoulRegen": bonus.Regen += v; break;
				case "GC_SoulReach": bonus.Reach += v; break;
				case "GC_SoulShield": bonus.Shield += v; break;
				case "GC_SoulBurst": bonus.Burst += v; break;
			}
		}
		bonus.Rest = Mathf.Clamp(bonus.Rest, 0f, 80f);
		bonus.Resist = Mathf.Clamp(bonus.Resist, 0f, 80f);
		if (Cache.Count > 256)
		{
			Cache.Clear();
		}
		Cache[json] = bonus;
		return bonus;
	}
}

/// <summary>
/// Wirkung der Effekte am beschworenen Tier: Die Werte schreibt der Stein beim Beschwören ins Tier (ZDO), so gelten sie auf
/// jedem Rechner (Treffer rechnet der Angreifer). Tempo über Valheims Tempo-Modifikatoren, Schaden und Schutz beim Treffer,
/// Heilung alle 10 s beim Besitzer.
/// Leben (Review 07.11.2026): nicht mehr über GetMaxHealth, denn GC_Tiere setzt das Höchstleben jede Sekunde aus Grundwert ×
/// Faktor und hielte den erhöhten Wert für einen neuen Grundwert (das Leben wuchs ohne Ende). GC_Tiere liest gc_soul_fx_hp
/// und rechnet es in seinen Faktor ein; ohne GC_Tiere setzt der Stein das Höchstleben selbst, mit denselben Merkern im Tier
/// (gc_care_hpbase, gc_care_hpfactor), damit beide gleich rechnen.
/// </summary>
internal static class SoulBonusPatches
{
	internal static readonly int HealthHash = "gc_soul_fx_hp".GetStableHashCode();
	internal static readonly int DamageHash = "gc_soul_fx_dmg".GetStableHashCode();
	internal static readonly int ResistHash = "gc_soul_fx_res".GetStableHashCode();
	internal static readonly int SpeedHash = "gc_soul_fx_spd".GetStableHashCode();
	internal static readonly int RegenHash = "gc_soul_fx_regen".GetStableHashCode();
	internal static readonly int ShieldHash = "gc_soul_fx_shield".GetStableHashCode(); // bis wann (Weltzeit-Ticks) halber Schaden
	/// <summary>Alle Kommazahl-Werte der Effekte am Tier (ziehen beim Aufwachsen mit).</summary>
	internal static readonly int[] FloatHashes = { HealthHash, DamageHash, ResistHash, SpeedHash, RegenHash };
	private static readonly int HpBaseHash = "gc_care_hpbase".GetStableHashCode();
	private static readonly int HpFactorHash = "gc_care_hpfactor".GetStableHashCode();
	private const float BurstRadius = 5f;
	private const float RegenEvery = 10f;
	private static float nextRegen;
	private static float nextHealth;
	private static bool? careRuns;
	private static readonly List<Character> Near = new();

	/// <summary>Rechnet GC_Tiere (Tierpflege) das Leben der Tiere? Dann nimmt es den Bonus mit, sonst der Stein selbst.</summary>
	private static bool CareRuns
	{
		get
		{
			careRuns ??= GcKern.Modules.Any(m => m.Info.Id == "tiere");
			return careRuns.Value;
		}
	}

	/// <summary>Beim Beschwören (Besitzer): die Werte des Steins ins Tier, nicht vorhandene löschen (das Tier kam vielleicht mit alten).</summary>
	internal static void Write(ZDO zdo, SoulBonus bonus)
	{
		Set(zdo, HealthHash, bonus.Health);
		Set(zdo, DamageHash, bonus.Damage);
		Set(zdo, ResistHash, bonus.Resist);
		Set(zdo, SpeedHash, bonus.Speed);
		Set(zdo, RegenHash, bonus.Regen);
		if (bonus.Shield > 0f && ZNet.instance != null)
		{
			zdo.Set(ShieldHash, ZNet.instance.GetTime().AddSeconds(bonus.Shield).Ticks);
		}
		else
		{
			zdo.RemoveLong(ShieldHash);
		}
	}

	private static void Set(ZDO zdo, int hash, float value)
	{
		if (value > 0f)
		{
			zdo.Set(hash, value);
		}
		else
		{
			zdo.RemoveFloat(hash);
		}
	}

	internal static float Of(Character? character, int hash)
	{
		if (character == null || character.IsPlayer())
		{
			return 0f;
		}
		ZNetView? view = character.m_nview;
		return view != null && view.IsValid() ? view.GetZDO().GetFloat(hash, 0f) : 0f;
	}

	/// <summary>Seelenstoß beim Erscheinen: Geistschaden an Gegnern des Tiers im Umkreis, als Treffer des Beschwörers.</summary>
	internal static void Burst(Character animal, Player summoner, float damage)
	{
		if (damage <= 0f)
		{
			return;
		}
		Near.Clear();
		Character.GetCharactersInRange(animal.transform.position, BurstRadius, Near);
		foreach (Character target in Near)
		{
			if (target == animal || target.IsPlayer() || target.IsTamed() || target.IsDead() || !BaseAI.IsEnemy(animal, target))
			{
				continue;
			}
			HitData hit = new();
			hit.m_damage.m_spirit = damage;
			hit.m_point = target.GetCenterPoint();
			hit.m_dir = (target.transform.position - animal.transform.position).normalized;
			hit.SetAttacker(summoner);
			target.Damage(hit);
		}
	}

	/// <summary>Jede Sekunde beim Besitzer das Leben (nur ohne GC_Tiere), alle 10 s Tiere mit Heilende Seele heilen.</summary>
	internal static void Tick()
	{
		if (Time.time >= nextHealth)
		{
			nextHealth = Time.time + 1f;
			if (!CareRuns)
			{
				ApplyHealthAll();
			}
		}
		if (Time.time < nextRegen)
		{
			return;
		}
		nextRegen = Time.time + RegenEvery;
		foreach (Character character in Character.GetAllCharacters())
		{
			ZNetView? view = character.m_nview;
			if (character.IsPlayer() || character.IsDead() || view == null || !view.IsValid() || !view.IsOwner())
			{
				continue;
			}
			float regen = view.GetZDO().GetFloat(RegenHash, 0f);
			if (regen > 0f && character.GetHealth() < character.GetMaxHealth() && Calm(character))
			{
				character.Heal(character.GetMaxHealth() * regen / 100f, true);
			}
		}
	}

	/// <summary>Ohne GC_Tiere: Höchstleben der eigenen Tiere mit Seele = Grundwert × (1 + Seelenleben), wie AnimalCare.Apply.</summary>
	/// <summary>Gorduan, 30.12.2026: animals heal only out of combat: no target, and not hurt for ten seconds (as in GC_Tiere).</summary>
	private static bool Calm(Character animal)
	{
		BaseAI? ai = animal.GetBaseAI();
		if (ai == null)
		{
			return true;
		}
		Character? target = ai.GetTargetCreature();
		return ai.m_timeSinceHurt >= 10f && (target == null || target.IsDead());
	}

	private static void ApplyHealthAll()
	{
		foreach (Character character in Character.GetAllCharacters())
		{
			ZNetView? view = character.m_nview;
			if (character.IsPlayer() || character.IsDead() || view == null || !view.IsValid() || !view.IsOwner() || character.GetHealth() <= 0f)
			{
				continue;
			}
			ZDO zdo = view.GetZDO();
			if (zdo.GetString(SoulActions.SoulHash, "").Length == 0)
			{
				continue;
			}
			ApplyHealth(character, zdo, 1f + Mathf.Max(0f, zdo.GetFloat(HealthHash, 0f)) / 100f);
		}
	}

	private static void ApplyHealth(Character animal, ZDO zdo, float factor)
	{
		float max = animal.GetMaxHealth();
		float storedBase = zdo.GetFloat(HpBaseHash, 0f);
		float storedFactor = zdo.GetFloat(HpFactorHash, 1f);
		bool ours = storedBase > 0f && Mathf.Abs(max - storedBase * storedFactor) <= Mathf.Max(1f, max * 0.01f);
		float baseMax = ours ? storedBase : max; // Valheim hat es neu gesetzt (Laden bei vollem Leben, neue Stufe): neuer Grundwert
		if (baseMax <= 0f)
		{
			return;
		}
		float target = baseMax * factor;
		if (Mathf.Abs(max - target) > Mathf.Max(0.5f, target * 0.005f))
		{
			float share = max > 0f ? Mathf.Clamp01(animal.GetHealth() / max) : 1f;
			animal.SetMaxHealth(target);
			animal.SetHealth(Mathf.Max(1f, share * target));
		}
		if (factor <= 1.0001f)
		{
			if (storedBase > 0f)
			{
				zdo.Set(HpBaseHash, 0f);
				zdo.Set(HpFactorHash, 1f);
			}
			return;
		}
		if (Mathf.Abs(storedBase - baseMax) > 0.01f)
		{
			zdo.Set(HpBaseHash, baseMax);
		}
		if (Mathf.Abs(storedFactor - factor) > 0.0001f)
		{
			zdo.Set(HpFactorHash, factor);
		}
	}

	internal static bool Shielded(Character character)
	{
		ZNetView? view = character.m_nview;
		if (character.IsPlayer() || view == null || !view.IsValid() || ZNet.instance == null)
		{
			return false;
		}
		long until = view.GetZDO().GetLong(ShieldHash, 0L);
		return until != 0L && ZNet.instance.GetTime().Ticks < until;
	}
}

[HarmonyPatch(typeof(SEMan), nameof(SEMan.ApplyStatusEffectSpeedMods))]
internal static class SoulSpeedPatch
{
	private static void Postfix(SEMan __instance, ref float speed)
	{
		float bonus = SoulBonusPatches.Of(__instance.m_character, SoulBonusPatches.SpeedHash);
		if (bonus > 0f)
		{
			speed *= 1f + bonus / 100f;
		}
	}
}

/// <summary>Treffer: Wilde Seele (Schaden des Tiers), Seelenpanzer und Seelenschild (Schaden am Tier).</summary>
[HarmonyPatch(typeof(Character), nameof(Character.Damage))]
internal static class SoulHitPatch
{
	private static void Prefix(Character __instance, HitData hit)
	{
		if (hit == null)
		{
			return;
		}
		float damage = SoulBonusPatches.Of(hit.GetAttacker(), SoulBonusPatches.DamageHash);
		if (damage > 0f)
		{
			hit.ApplyModifier(1f + damage / 100f);
		}
		float resist = SoulBonusPatches.Of(__instance, SoulBonusPatches.ResistHash);
		if (resist > 0f)
		{
			hit.ApplyModifier(1f - resist / 100f);
		}
		if (SoulBonusPatches.Shielded(__instance))
		{
			hit.ApplyModifier(0.5f);
		}
	}
}
