using BepInEx.Configuration;
using GC.Shared;
using HarmonyLib;
using UnityEngine;

namespace GC.Server.Leash;

/// <summary>
/// Summoned skeletons and training dummies (Gorduan, 30.12.2026): skeletons attack dummies when no real enemy is around, so their
/// master trains blood magic. In return dummies deal double damage to them, and after a hit by a dummy they cannot be healed
/// for 10 seconds. Valheim's FindEnemy skips dummies (m_aiSkipTarget); hitting one already counts for the master's skill.
/// </summary>
internal static class SkeletonTraining
{
	private const float SearchRange = 15f;
	private const float DamageFactor = 2f;
	internal const float NoHealSeconds = 10f;
	private const string Skeleton = "Skeleton_Friendly";

	/// <summary>In the skeleton: world time (ticks) of the last hit by a dummy.</summary>
	private static readonly int HitHash = "gc_dummy_hit".GetStableHashCode();

	internal static ConfigEntry<bool> Enabled = null!;

	internal static void Init(ConfigFile config)
	{
		Enabled = Gc.BindSynced(config, "Beschworene Skelette", "AttackTrainingDummies", true, "Beschworene Skelette greifen Trainingspuppen an, wenn kein Gegner in der Nähe ist. Puppen treffen sie doppelt so hart, danach heilen sie 10 Sekunden lang nicht.");
	}

	internal static bool Is(Character character) => character != null && !character.IsPlayer() && character.IsTamed() && character.gameObject.name.StartsWith(Skeleton, System.StringComparison.Ordinal);

	internal static bool IsDummy(Character? character) => character != null && character.GetFaction() == Character.Faction.TrainingDummy;

	/// <summary>Nearest dummy in range of the skeleton and, if it follows somebody, in reach of its master.</summary>
	internal static Character? NearestDummy(MonsterAI ai)
	{
		Character? best = null;
		float distance = SearchRange;
		GameObject? master = ai.GetFollowTarget();
		foreach (Character other in Character.GetAllCharacters())
		{
			if (!IsDummy(other) || other.IsDead() || (master != null && Vector3.Distance(other.transform.position, master.transform.position) > ai.m_alertRange))
			{
				continue;
			}
			float d = Vector3.Distance(other.transform.position, ai.transform.position);
			if (d < distance && BaseAI.IsEnemy(ai.m_character, other))
			{
				distance = d;
				best = other;
			}
		}
		return best;
	}

	internal static void Hit(Character skeleton, HitData hit)
	{
		hit.ApplyModifier(DamageFactor);
		if (ZNet.instance != null)
		{
			skeleton.m_nview.GetZDO().Set(HitHash, ZNet.instance.GetTime().Ticks);
		}
	}

	internal static bool HealBlocked(Character skeleton)
	{
		long hit = skeleton.m_nview.GetZDO().GetLong(HitHash, 0L);
		if (hit == 0L || ZNet.instance == null)
		{
			return false;
		}
		double seconds = (ZNet.instance.GetTime() - new System.DateTime(hit)).TotalSeconds;
		return seconds >= 0.0 && seconds < NoHealSeconds;
	}
}

/// <summary>No enemy found: look for a dummy, at the pace of Valheim's own search (the timer has just been set again).</summary>
[HarmonyPatch(typeof(MonsterAI), "UpdateTarget")]
internal static class SkeletonTargetPatch
{
	private static void Prefix(MonsterAI __instance, float dt, out bool __state) => __state = __instance.m_updateTargetTimer - dt <= 0f;

	private static void Postfix(MonsterAI __instance, bool __state)
	{
		if (!__state || !SkeletonTraining.Enabled.Value || __instance.m_targetCreature != null || __instance.m_character == null || !SkeletonTraining.Is(__instance.m_character))
		{
			return;
		}
		Character? dummy = SkeletonTraining.NearestDummy(__instance);
		if (dummy != null)
		{
			__instance.m_targetCreature = dummy;
			__instance.m_targetStatic = null;
			__instance.m_timeSinceSensedTargetCreature = 0f;
			__instance.m_timeSinceAttacking = 0f;
		}
	}
}

/// <summary>At the network owner of the skeleton: hits by a dummy count double and stop healing.</summary>
[HarmonyPatch(typeof(Character), "RPC_Damage")]
internal static class SkeletonDummyHitPatch
{
	private static void Prefix(Character __instance, HitData hit)
	{
		if (hit != null && SkeletonTraining.Enabled.Value && __instance.m_nview != null && __instance.m_nview.IsValid() && __instance.m_nview.IsOwner()
			&& SkeletonTraining.Is(__instance) && SkeletonTraining.IsDummy(hit.GetAttacker()))
		{
			SkeletonTraining.Hit(__instance, hit);
		}
	}
}

[HarmonyPatch(typeof(Character), "RPC_Heal")]
internal static class SkeletonNoHealPatch
{
	private static bool Prefix(Character __instance) =>
		!SkeletonTraining.Enabled.Value || __instance.m_nview == null || !__instance.m_nview.IsValid() || !SkeletonTraining.Is(__instance) || !SkeletonTraining.HealBlocked(__instance);
}
