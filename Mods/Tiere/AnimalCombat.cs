using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace GC.Server.Leash;

/// <summary>
/// Gorduan, 30.12.2026: Tamed animals were too strong against bosses, and healed through every fight.
///
/// Bosses: all bonuses of the animal count only half (levels, leash, enchantments, soulstone, stars above two), for the damage
/// dealt to the boss and for the protection against it (hits of the boss are scaled up).
/// Healing per second keeps its strength but pauses in combat: while the animal has a target, and for CalmSeconds after it was
/// hurt or hit something.
/// </summary>
internal static class AnimalCombat
{
	/// <summary>How much of an animal's bonuses and of the stars above two counts against bosses.</summary>
	internal const float BossShare = 0.5f;

	private static readonly int SoulDamageHash = "gc_soul_fx_dmg".GetStableHashCode();
	private static readonly int SoulResistHash = "gc_soul_fx_res".GetStableHashCode();
	private const int FullStars = 2;
	private const float CalmSeconds = 10f;

	private static readonly Dictionary<Character, float> LastHit = new();

	internal static void NoteHit(Character animal)
	{
		if (LastHit.Count > 256)
		{
			foreach (Character old in LastHit.Where(e => e.Key == null || Time.time - e.Value > CalmSeconds).Select(e => e.Key).ToList())
			{
				LastHit.Remove(old);
			}
		}
		LastHit[animal] = Time.time;
	}

	/// <summary>Runs at the owner of the animal, like the healing itself.</summary>
	internal static bool InCombat(Character animal)
	{
		if (LastHit.TryGetValue(animal, out float hit) && Time.time - hit < CalmSeconds)
		{
			return true;
		}
		BaseAI? ai = animal.GetBaseAI();
		if (ai == null)
		{
			return false;
		}
		Character? target = ai.GetTargetCreature();
		return ai.m_timeSinceHurt < CalmSeconds || target != null && !target.IsDead();
	}

	/// <summary>Stars above two count half; perStar as in Valheim: damage 0.5, health 1.</summary>
	private static float StarRatio(Character animal, float perStar)
	{
		int stars = Mathf.Max(0, animal.GetLevel() - 1);
		if (stars <= FullStars)
		{
			return 1f;
		}
		return (1f + perStar * (FullStars + BossShare * (stars - FullStars))) / (1f + perStar * stars);
	}

	private static float Soul(Character animal, int hash)
	{
		ZNetView? view = animal.m_nview;
		return view != null && view.IsValid() ? Mathf.Max(0f, view.GetZDO().GetFloat(hash, 0f)) / 100f : 0f;
	}

	/// <summary>Leash bonus + levels: the part of the damage sum that Care applies (1 for everything that is not a bonded animal).</summary>
	internal static float CareSum(Character? character) =>
		character != null && Care.Animals.TryGetValue(character, out Care.Stats stats) ? 1f + stats.Damage : 1f;

	/// <summary>Damage from the enchantments of leash, whistle and saddle, as a share.</summary>
	internal static float BondDamage(Character character, BondStats bond)
	{
		float percent = bond.Damage + LeashUniqueEffects.Kin(bond, character); // species leash: only for its species
		if (bond.Berserk > 0f && character.GetHealthPercentage() < 0.3f)
		{
			percent += bond.Berserk;
		}
		return percent / 100f;
	}

	/// <summary>
	/// Gorduan, 30.12.2026: leash, levels, enchantments, soulstone and attack speed add up instead of multiplying each other.
	/// This is the sum without attack speed.
	/// </summary>
	private static float DamageSum(Character animal, float soul) =>
		CareSum(animal) + (Bonds.TryGet(animal, out BondStats bond) ? BondDamage(animal, bond) + Elements(bond) : 0f) + soul;

	/// <summary>Elemental damage from enchantments, as a share of the plain hit.</summary>
	private static float Elements(BondStats bond) => (bond.Fire + bond.Frost + bond.Lightning + bond.Spirit + bond.Poison) / 100f;

	/// <summary>Maximum health of the animal as a multiple of the plain one, as in Care.Apply (1 without bonuses).</summary>
	internal static float CareHealth(Character animal) =>
		Care.Animals.TryGetValue(animal, out Care.Stats stats) ? 1f + stats.Leash + 2f * stats.Level + Care.SoulHealth(animal) : 1f;

	/// <summary>Attack speed as a share of the damage sum, so that +50 % speed is worth as much as +50 % damage.</summary>
	internal static float SpeedShare(Character animal, BondStats bond) =>
		bond.AttackSpeed / 100f / DamageSum(animal, Soul(animal, SoulDamageHash));

	/// <summary>Half of everything above the plain animal, as a factor on a hit that already carries the whole.</summary>
	private static float HalfBonus(float total) => total > 1f ? (1f + BossShare * (total - 1f)) / total : 1f;

	/// <summary>Factor for a hit of this animal: the soulstone (applied by its own mod as a factor) joins the sum; bosses take half of all bonuses.</summary>
	internal static float DealtFactor(Character animal, bool boss)
	{
		float soul = Soul(animal, SoulDamageHash);
		float sum = DamageSum(animal, soul);
		float factor = soul > 0f ? sum / ((sum - soul) * (1f + soul)) : 1f;
		if (boss)
		{
			float speed = Bonds.TryGet(animal, out BondStats bond) ? bond.AttackSpeed / 100f : 0f;
			factor *= HalfBonus(sum + speed) * StarRatio(animal, 0.5f);
		}
		return factor;
	}

	/// <summary>
	/// Factor for a hit of a boss on this animal (at least 1): half of its extra health and of the soulstone's protection.
	/// elemental: further factor for the elemental part, so that elemental protection counts half as well.
	/// </summary>
	internal static float TakenFactor(Character animal, out float elemental)
	{
		float total = CareHealth(animal);
		float keep = 1f;
		if (Bonds.TryGet(animal, out BondStats bond))
		{
			total += Mathf.Max(0f, bond.Health + LeashUniqueEffects.Kin(bond, animal)) / 100f;
			keep = 1f - Mathf.Min(bond.Resist, 75f) / 100f;
		}
		total /= 1f - Mathf.Min(0.9f, Soul(animal, SoulResistHash));
		elemental = HalfBonus(total) / HalfBonus(total / keep);
		return 1f / (HalfBonus(total) * StarRatio(animal, 1f));
	}

	internal static bool IsAnimal(Character? character) =>
		character != null && !character.IsPlayer() && character.IsTamed() && !Care.Summoned(character);

	internal static void Scale(HitData hit, float factor)
	{
		hit.ApplyModifier(factor);
		hit.m_damage.m_damage *= factor; // ApplyModifier skips the general damage
		hit.m_damage.m_nonPlayer *= factor;
	}
}

/// <summary>Runs once, at the attacker, before the hit is sent to the victim's owner.</summary>
[HarmonyPatch(typeof(Character), nameof(Character.Damage))]
internal static class AnimalCombatDealtPatch
{
	private static void Prefix(Character __instance, HitData hit)
	{
		if (hit == null || hit.m_attacker.IsNone())
		{
			return;
		}
		Character? attacker = hit.GetAttacker();
		if (attacker == null || attacker == __instance || !AnimalCombat.IsAnimal(attacker))
		{
			return;
		}
		AnimalCombat.NoteHit(attacker);
		float factor = AnimalCombat.DealtFactor(attacker, __instance.IsBoss());
		if (factor != 1f)
		{
			AnimalCombat.Scale(hit, factor);
		}
	}
}

/// <summary>Runs at the owner of the animal, who also knows its bonuses (Care.Animals).</summary>
[HarmonyPatch(typeof(Character), nameof(Character.RPC_Damage))]
internal static class AnimalCombatTakenPatch
{
	private static void Prefix(Character __instance, HitData hit)
	{
		if (hit == null || hit.m_attacker.IsNone() || !AnimalCombat.IsAnimal(__instance) || !__instance.IsOwner())
		{
			return;
		}
		Character? attacker = hit.GetAttacker();
		if (attacker != null && attacker.IsBoss() && !attacker.IsTamed())
		{
			AnimalCombat.Scale(hit, AnimalCombat.TakenFactor(__instance, out float elemental));
			hit.m_damage.m_fire *= elemental;
			hit.m_damage.m_frost *= elemental;
			hit.m_damage.m_lightning *= elemental;
			hit.m_damage.m_poison *= elemental;
			hit.m_damage.m_spirit *= elemental;
		}
	}
}
