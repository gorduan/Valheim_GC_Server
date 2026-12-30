using System.Collections.Generic;
using GC.Shared;
using HarmonyLib;
using UnityEngine;

namespace GC.Server.Leash;

/// <summary>
/// Whistle orders for animals without a leash (Gorduan, 30.12.2026: whistles reach every own animal in range). They run on the
/// computer of the player who whistled; it takes over the animal like a leash does.
///  * Go: walks to the spot and stays there (Valheim's own "stay").
///  * Attack: fights the target, then does what it did before (follow, stay, or back to where it was).
/// They get the speed of the whistle for BuffSeconds, not its enchantments; those are for leashed animals.
/// </summary>
internal static class FreeOrders
{
	private sealed class Order
	{
		public Tameable Tame = null!;
		public ZNetView View = null!;
		public Vector3? GoTo;
		public Character? Target;
		public bool Attacking;
		public Vector3 Start;
		public float Since;
		public float SpeedUntil;
		public BondStats? Speed;
	}

	private const float GoToTimeout = 40f;
	private const float AttackTimeout = 30f;
	private const float ChaseLimit = 60f;

	private static readonly Dictionary<Character, Order> Orders = new();
	private static readonly List<Character> Done = new();
	private static readonly List<Tameable> Found = new();

	internal static bool Any => Orders.Count > 0;

	/// <summary>Own animals without a leash in range that could take an order (not tied, ridden, fainted, escaped or summoned).</summary>
	internal static List<Tameable> InRange(Player player, float range)
	{
		Found.Clear();
		if (!Owners.Enabled.Value)
		{
			return Found; // without owners nobody could tell whose animals answer the whistle
		}
		foreach (Character animal in Character.GetAllCharacters())
		{
			if (animal == null || animal.IsPlayer() || !animal.IsTamed() || animal.IsDead() || animal.m_nview == null || !animal.m_nview.IsValid()
				|| Vector3.Distance(animal.transform.position, player.transform.position) > range || Links.ForAnimal(animal) != null)
			{
				continue;
			}
			Tameable? tame = animal.GetComponent<Tameable>();
			ZDO zdo = animal.m_nview.GetZDO();
			if (tame == null || tame.HaveRider() || Care.Summoned(animal) || Illusions.IsIllusion(animal) || Bonds.IsFainted(animal) || zdo.GetBool(Plugin.EscapedHash)
				|| Posts.IsTied(zdo) || Links.HolderOf(zdo) != null || Owners.OwnerOf(zdo) == 0L || !Owners.MayUse(player, zdo))
			{
				continue;
			}
			Found.Add(tame);
		}
		return Found;
	}

	internal static bool TrySend(Tameable tame, Vector3 point, WhistleTier tier, out string message)
	{
		string name = tame.GetHoverName();
		if (!Control.Ready(tame, name, out message))
		{
			return false;
		}
		BaseAI? ai = tame.m_character.GetBaseAI();
		if (ai == null || !ai.HavePath(point))
		{
			message = GcLoc.Get("gcls_cmd_no_path", name);
			return false;
		}
		Order order = Begin(tame, tier);
		order.GoTo = point;
		if (ai is MonsterAI monster)
		{
			monster.SetFollowTarget(null);
		}
		tame.m_nview.GetZDO().Set(ZDOVars.s_follow, "");
		ai.SetPatrolPoint(point);
		message = "";
		return true;
	}

	internal static bool TrySic(Tameable tame, Character? target, WhistleTier tier, out string message)
	{
		Character animal = tame.m_character;
		string name = tame.GetHoverName();
		if (!Young.CanAttack(animal))
		{
			message = GcLoc.Get("gcls_cmd_cant_attack", name);
			return false;
		}
		if (!Control.Ready(tame, name, out message) || !Control.ValidTarget(animal, name, target, out message))
		{
			return false;
		}
		if (Vector3.Distance(animal.transform.position, target!.transform.position) > ChaseLimit)
		{
			message = GcLoc.Get("gcls_cmd_too_far", name, ChaseLimit.ToString("0"));
			return false;
		}
		Order order = Begin(tame, tier);
		order.Target = target;
		order.Attacking = true;
		message = "";
		return true;
	}

	private static Order Begin(Tameable tame, WhistleTier tier)
	{
		if (!tame.m_nview.IsOwner())
		{
			tame.m_nview.ClaimOwnership();
		}
		Control.StartPause(tame, 1f - tier.Reduction);
		return Orders[tame.m_character] = new Order
		{
			Tame = tame, View = tame.m_nview, Start = tame.transform.position, Since = Time.time,
			SpeedUntil = Time.time + Whistles.BuffSeconds, Speed = BondStats.None.ForWhistle(tier.Speed),
		};
	}

	/// <summary>Every frame (Bonds.Tick): end finished orders and add the speed of the whistle.</summary>
	internal static void Tick(Dictionary<Character, BondStats> animals)
	{
		if (Orders.Count == 0)
		{
			return;
		}
		Done.Clear();
		foreach (KeyValuePair<Character, Order> entry in Orders)
		{
			Character animal = entry.Key;
			Order order = entry.Value;
			if (animal == null || animal.IsDead() || !order.View.IsValid() || !order.View.IsOwner() || Links.ForAnimal(animal) != null || Posts.IsTied(order.View.GetZDO()) || order.Tame.HaveRider())
			{
				Done.Add(animal!);
				continue;
			}
			if (order.Attacking)
			{
				Character? target = order.Target;
				if (target == null || target.IsDead() || target.IsTamed() || !target.gameObject.activeInHierarchy || Vector3.Distance(animal.transform.position, target.transform.position) > ChaseLimit
					|| (Time.time - order.Since > AttackTimeout && animal.GetTimeSinceLastAttack() > AttackTimeout))
				{
					End(animal, order);
				}
			}
			else if (order.GoTo != null && Time.time - order.Since > GoToTimeout)
			{
				order.GoTo = null; // Valheim's "stay" brings it closer from here
			}
			if (Time.time < order.SpeedUntil && order.Speed != null)
			{
				animals[animal] = order.Speed;
			}
			else if (!order.Attacking && order.GoTo == null)
			{
				Done.Add(animal);
			}
		}
		foreach (Character animal in Done)
		{
			Orders.Remove(animal);
		}
	}

	/// <summary>Fight over: an animal that neither followed nor stayed walks back to where it was called from.</summary>
	private static void End(Character animal, Order order)
	{
		order.Attacking = false;
		order.Target = null;
		if (animal.GetBaseAI() is MonsterAI ai)
		{
			ai.m_targetCreature = null;
			if (ai.GetFollowTarget() == null && !ai.GetPatrolPoint(out _))
			{
				order.GoTo = order.Start;
				order.Since = Time.time;
			}
		}
	}

	internal static Character? TargetOf(Character animal) => Orders.TryGetValue(animal, out Order order) && order.Attacking && order.Target != null && !order.Target.IsDead() ? order.Target : null;

	internal static bool Walking(Character animal) => Orders.TryGetValue(animal, out Order order) && order.GoTo != null;

	/// <summary>Walk to the spot of the order; false when there is none.</summary>
	internal static bool Walk(BaseAI ai, float dt)
	{
		if (!Orders.TryGetValue(ai.m_character, out Order order) || order.GoTo is not Vector3 point)
		{
			return false;
		}
		float left = Utils.DistanceXZ(ai.transform.position, point);
		if (ai.MoveTo(dt, point, 0.5f, left > 4f) || left < 1f)
		{
			order.GoTo = null; // there, or the path ends here
			ai.StopMoving();
		}
		return true;
	}

	internal static void Reset() => Orders.Clear();
}

/// <summary>Order "go": without a target and without following, Valheim lets animals idle; walk to the spot instead.</summary>
[HarmonyPatch(typeof(BaseAI), nameof(BaseAI.IdleMovement))]
internal static class FreeOrderIdlePatch
{
	private static bool Prefix(BaseAI __instance, float dt) => !FreeOrders.Any || __instance.m_character == null || !FreeOrders.Walk(__instance, dt);
}

/// <summary>Order "go": no food on the way.</summary>
[HarmonyPatch(typeof(MonsterAI), "UpdateConsumeItem")]
internal static class FreeOrderFoodPatch
{
	private static bool Prefix(MonsterAI __instance, ref bool __result)
	{
		if (!FreeOrders.Any || __instance.m_character == null || !FreeOrders.Walking(__instance.m_character))
		{
			return true;
		}
		__result = false;
		return false;
	}
}

/// <summary>
/// Order "attack": this target until it is dead or gone, like on the leash (LeashTargetPatch). Valheim drops targets of tamed
/// animals far from their master or their place; its alert range is read only there and is lifted for the call.
/// </summary>
[HarmonyPatch(typeof(MonsterAI), "UpdateTarget")]
internal static class FreeOrderTargetPatch
{
	private static void Prefix(MonsterAI __instance, out float __state)
	{
		__state = -1f;
		if (FreeOrders.Any && __instance.m_character != null && FreeOrders.TargetOf(__instance.m_character) != null)
		{
			__state = __instance.m_alertRange;
			__instance.m_alertRange = float.MaxValue;
		}
	}

	private static void Postfix(MonsterAI __instance, ref bool canHearTarget, ref bool canSeeTarget)
	{
		if (!FreeOrders.Any || __instance.m_character == null)
		{
			return;
		}
		if (FreeOrders.Walking(__instance.m_character))
		{
			if (__instance.m_targetCreature != null)
			{
				__instance.m_targetCreature = null;
				__instance.SetTargetInfo(ZDOID.None);
			}
			canHearTarget = canSeeTarget = false;
			return;
		}
		Character? target = FreeOrders.TargetOf(__instance.m_character);
		if (target == null)
		{
			return;
		}
		if (__instance.m_targetCreature != target)
		{
			__instance.m_targetCreature = target;
			__instance.SetTargetInfo(target.GetZDOID());
		}
		__instance.m_targetStatic = null;
		canSeeTarget = __instance.CanSeeTarget(target);
		canHearTarget = true;
		__instance.m_timeSinceSensedTargetCreature = 0f;
		__instance.m_timeSinceAttacking = Mathf.Min(__instance.m_timeSinceAttacking, 30f);
		if (!__instance.IsAlerted())
		{
			__instance.SetAlerted(true);
		}
	}

	private static void Finalizer(MonsterAI __instance, float __state)
	{
		if (__state >= 0f)
		{
			__instance.m_alertRange = __state;
		}
	}
}
