using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using GC.Shared;
using HarmonyLib;
using UnityEngine;

namespace GC.Server.Souls;

/// <summary>
/// Stone and animal share one fate (Gorduan, 30.12.2026): a destroyed stone kills its animal, wherever it is, and an animal that
/// dies for good takes its stone with it. "For good" is slaughtering with the butcher knife by somebody who may use the animal;
/// every other death sends the soul back into the stone, as before.
/// Ways to destroy a stone: our trash key, the obliterator, EpicLoot's sacrifice, lying on the ground until Valheim removes it.
/// </summary>
internal static class SoulEnd
{
	private const string RpcStoneGone = "GC_SoulStoneGone";
	private const string RpcKill = "GC_SoulKill";

	internal static void Init(Harmony harmony)
	{
		GcHooks.ItemDestroyed += StoneGone;
		GcHooks.DestroyWarning = item => SoulStones.IsStone(item) && SoulStones.Soul(item) != null ? GcLoc.Get("gcsl_warn_destroy", SoulStones.AnimalText(item)) : null;
		if (Chainloader.PluginInfos.ContainsKey(SoulMagic.EpicLootGuid))
		{
			System.Type? type = AccessTools.TypeByName("EpicLoot_UnityLib.InventoryManagement");
			MethodInfo? sacrifice = type != null ? AccessTools.Method(type, "RemoveExactOutside") : null;
			if (sacrifice != null)
			{
				harmony.Patch(sacrifice, postfix: new HarmonyMethod(typeof(SoulEnd), nameof(SacrificedPostfix)));
			}
			else
			{
				SoulStones.Log.LogWarning("Seelenstein: EpicLoots Opfern nicht gefunden, das Tier eines geopferten Steins bleibt am Leben.");
			}
		}
	}

	internal static void RegisterRpcs()
	{
		ZRoutedRpc.instance.Register<string>(RpcStoneGone, OnStoneGone);
		ZRoutedRpc.instance.Register<ZDOID, string>(RpcKill, OnKill);
	}

	/// <summary>EpicLoot removes an exact item only when it is sacrificed; the result is the amount taken.</summary>
	private static void SacrificedPostfix(ItemDrop.ItemData __0, int __result)
	{
		if (__result > 0)
		{
			StoneGone(__0);
		}
	}

	/// <summary>In the game that destroyed the stone.</summary>
	internal static void StoneGone(ItemDrop.ItemData item)
	{
		if (!SoulStones.IsStone(item) || SoulStones.Soul(item) == null || ZRoutedRpc.instance == null)
		{
			return;
		}
		if (Player.m_localPlayer != null)
		{
			Player.m_localPlayer.Message(MessageHud.MessageType.Center, GcLoc.Get("gcsl_msg_stone_gone", SoulStones.AnimalText(item)));
		}
		if (item.m_customData.TryGetValue(SoulStones.SecretKey, out string secret))
		{
			ZRoutedRpc.instance.InvokeRoutedRPC(RpcStoneGone, secret); // to the server
		}
	}

	/// <summary>At the server: it knows every animal, loaded or not, and tells the game that runs it.</summary>
	private static void OnStoneGone(long sender, string secret)
	{
		if (ZNet.instance == null || !ZNet.instance.IsServer() || secret.Length == 0)
		{
			return;
		}
		string soul = SoulStones.HashOf(secret); // only the stone knows the secret, the animal shows just its hash
		SoulRegistry.Drop(soul);
		if (SoulRegistry.Find(soul) == null)
		{
			return; // it was in the stone or already dead
		}
		SoulStones.Log.LogInfo($"Seelenstein vernichtet (Sitzung {sender}): sein Tier stirbt.");
		ZNet.instance.StartCoroutine(KillUntilGone(soul, secret));
	}

	/// <summary>The animal may change its network owner while the order is on its way: repeat until it is dead.</summary>
	private static IEnumerator KillUntilGone(string soul, string secret)
	{
		for (int i = 0; i < 12 && ZDOMan.instance != null && SoulRegistry.Find(soul) is ZDO zdo; i++)
		{
			Order(zdo, secret);
			yield return new WaitForSeconds(5f);
		}
	}

	private static void Order(ZDO zdo, string secret)
	{
		if (zdo.HasOwner() && !zdo.IsOwner() && ZNet.instance.GetPeer(zdo.GetOwner()) != null)
		{
			ZRoutedRpc.instance.InvokeRoutedRPC(zdo.GetOwner(), RpcKill, zdo.m_uid, secret);
			return;
		}
		zdo.SetOwner(ZDOMan.GetSessionID());
		Kill(zdo);
	}

	/// <summary>The sender of a routed RPC can be forged, so the secret of the stone is checked here as well.</summary>
	private static void OnKill(long sender, ZDOID id, string secret)
	{
		if (ZRoutedRpc.instance != null && sender == ZRoutedRpc.instance.GetServerPeerID() && ZDOMan.instance?.GetZDO(id) is ZDO zdo && zdo.IsOwner()
			&& zdo.GetString(SoulActions.SoulHash, "") == SoulStones.HashOf(secret))
		{
			Kill(zdo);
		}
	}

	private static void Kill(ZDO zdo)
	{
		ZNetView? view = ZNetScene.instance != null ? ZNetScene.instance.FindInstance(zdo) : null;
		Character? animal = view != null ? view.GetComponent<Character>() : null;
		if (animal == null)
		{
			ZDOMan.instance.DestroyZDO(zdo); // nobody near: it is simply gone
			return;
		}
		zdo.Set(SoulActions.SoulHash, ""); // no soul left to return: Valheim's normal death
		animal.SetHealth(0f);
		animal.CheckDeath();
	}

	/// <summary>Killed with the butcher knife by somebody who may use the animal?</summary>
	internal static bool Slaughtered(Character animal, ZDO zdo)
	{
		if (animal.m_lastHit?.GetAttacker() is not Player killer || killer.m_nview == null || !killer.m_nview.IsValid() || ObjectDB.instance == null)
		{
			return false;
		}
		// the item in hand is only known to the killer's own game, its prefab is in the ZDO for everybody
		GameObject? weapon = ObjectDB.instance.GetItemPrefab(killer.m_nview.GetZDO().GetInt(ZDOVars.s_rightItem));
		return weapon != null && weapon.GetComponent<ItemDrop>() is ItemDrop item && item.m_itemData.m_shared.m_tamedOnly && GcHooks.MayUseAnimal(killer, zdo);
	}
}

/// <summary>Obliterator: every stone that is gone after a step of its coroutine was destroyed by it.</summary>
[HarmonyPatch]
internal static class SoulIncineratorPatch
{
	private static MethodBase TargetMethod() => AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(Incinerator), "Incinerate"));

	private static void Prefix(object __instance, out (Inventory Inventory, List<ItemDrop.ItemData> Stones)? __state)
	{
		__state = null;
		if (Traverse.Create(__instance).Field("<>4__this").GetValue() is Incinerator incinerator && incinerator.m_container != null && incinerator.m_container.GetInventory() is Inventory inventory)
		{
			List<ItemDrop.ItemData> stones = inventory.GetAllItems().Where(i => SoulStones.IsStone(i) && SoulStones.Soul(i) != null).ToList();
			if (stones.Count > 0)
			{
				__state = (inventory, stones);
			}
		}
	}

	private static void Postfix((Inventory Inventory, List<ItemDrop.ItemData> Stones)? __state)
	{
		if (__state is not { } before)
		{
			return;
		}
		foreach (ItemDrop.ItemData stone in before.Stones)
		{
			// by soul: the container may have reloaded its items in between
			if (!before.Inventory.GetAllItems().Exists(i => SoulStones.IsStone(i) && SoulStones.Soul(i) == SoulStones.Soul(stone)))
			{
				SoulEnd.StoneGone(stone);
			}
		}
	}
}

/// <summary>Lying on the ground too long: Valheim removes the item at its owner.</summary>
[HarmonyPatch(typeof(ItemDrop), "TimedDestruction")]
internal static class SoulTimedDestructionPatch
{
	private static void Prefix(ItemDrop __instance, out bool __state) => __state = SoulStones.IsStone(__instance.m_itemData) && __instance.m_nview.IsValid();

	private static void Postfix(ItemDrop __instance, bool __state)
	{
		if (__state && !__instance.m_nview.IsValid())
		{
			SoulEnd.StoneGone(__instance.m_itemData);
		}
	}
}
