using System;
using System.Collections.Generic;
using System.Linq;
using GC.Shared;
using HarmonyLib;
using UnityEngine;

namespace GC.Server.Leash;

/// <summary>
/// Gorduan, 30.12.2026: Taking animals through a portal costs resources, by the biome the animal comes from. The portal asks first,
/// or names what is missing. Young animals are free, dungeon entrances too, and an animal inside a soulstone travels free on
/// purpose (that is what the stone is for).
/// </summary>
internal static class PortalToll
{
	/// <summary>Adult prefab → item and amount. Prefabs not listed here (young, animals of other mods) are free.</summary>
	internal const string DefaultCosts = "Boar=HardAntler:1, Hen=HardAntler:1, Deer=HardAntler:1, Neck=HardAntler:1, Bjorn=SurtlingCore:1, "
		+ "Wolf=FreezeGland:1, Lox=BlackMetal:1, Unbjorn=BlackMetal:1, Hare=BlackCore:1, Asksvin=MoltenCore:1, Moose=Gold:1, Seal=Gold:1";

	private static readonly Dictionary<string, (string Item, int Amount)> Costs = new();
	private static string? parsed;

	/// <summary>The player has agreed: the next Teleport goes through.</summary>
	internal static bool Paying;

	private static void Parse()
	{
		string text = Plugin.PortalCosts.Value;
		if (text == parsed)
		{
			return;
		}
		parsed = text;
		Costs.Clear();
		foreach (string entry in text.Split(','))
		{
			string[] pair = entry.Split('=');
			string[] cost = pair.Length == 2 ? pair[1].Split(':') : Array.Empty<string>();
			int amount = 1;
			if (cost.Length is 1 or 2 && (cost.Length == 1 || int.TryParse(cost[1].Trim(), out amount)) && amount > 0)
			{
				Costs[pair[0].Trim()] = (cost[0].Trim(), amount);
			}
			else if (entry.Trim().Length > 0)
			{
				Plugin.Log.LogWarning($"PortalCosts: „{entry.Trim()}“ ist nicht lesbar (Prefab=Item:Menge).");
			}
		}
	}

	/// <summary>Item (shared name) → amount for all leashed animals of this player.</summary>
	private static SortedDictionary<string, int> Price(Player player)
	{
		SortedDictionary<string, int> price = new(StringComparer.Ordinal);
		if (!Plugin.On || !Plugin.PortalTravel.Value || !Plugin.PortalCost.Value || ObjectDB.instance == null)
		{
			return price;
		}
		Parse();
		foreach (Link link in Links.Active)
		{
			if (link.Holder != player || link.Animal == null || link.Animal.IsDead()
				|| !Costs.TryGetValue(Utils.GetPrefabName(link.Animal.gameObject), out (string Item, int Amount) cost))
			{
				continue;
			}
			ItemDrop? item = ObjectDB.instance.GetItemPrefab(cost.Item)?.GetComponent<ItemDrop>();
			if (item == null)
			{
				continue; // unknown item in the config: free rather than a locked portal
			}
			string name = item.m_itemData.m_shared.m_name;
			price.TryGetValue(name, out int sum);
			price[name] = sum + cost.Amount;
		}
		return price;
	}

	/// <summary>Items that may pay: red-locked ones are never spent.</summary>
	private static List<ItemDrop.ItemData> Payable(Player player, string name) =>
		player.GetInventory().GetAllItems().Where(i => i.m_shared.m_name == name && !i.m_equipped && !Gc.IsHardLocked(i)).ToList();

	private static string Text(IEnumerable<KeyValuePair<string, int>> items) =>
		string.Join(", ", items.Select(e => $"{e.Value} × {Localization.instance.Localize(e.Key)}"));

	private static bool Same(SortedDictionary<string, int> a, SortedDictionary<string, int> b) => a.SequenceEqual(b);

	/// <summary>False: the portal waits for an answer or for missing items.</summary>
	internal static bool MayPass(TeleportWorld portal, Player player)
	{
		if (Paying || player != Player.m_localPlayer || player.IsTeleporting() || Links.Active.Count == 0
			|| !portal.TargetFound() || ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoPortals) || !player.IsTeleportable(portal.m_allowAllItems))
		{
			return true; // Valheim decides and gives its own message
		}
		SortedDictionary<string, int> price = Price(player);
		if (price.Count == 0)
		{
			return true;
		}
		if (UnifiedPopup.IsVisible())
		{
			return false;
		}
		List<KeyValuePair<string, int>> missing = price
			.Select(e => new KeyValuePair<string, int>(e.Key, e.Value - Payable(player, e.Key).Sum(i => i.m_stack))).Where(e => e.Value > 0).ToList();
		if (missing.Count > 0)
		{
			player.Message(MessageHud.MessageType.Center, GcLoc.Get("gcls_portal_missing", Text(missing)));
			return false;
		}
		UnifiedPopup.Push(new YesNoPopup(GcLoc.Get("gcls_portal_title"), GcLoc.Get("gcls_portal_text", Text(price)), () =>
		{
			UnifiedPopup.Pop();
			Pay(portal, player, price);
		}, UnifiedPopup.Pop, false));
		return false;
	}

	private static void Pay(TeleportWorld portal, Player player, SortedDictionary<string, int> agreed)
	{
		if (portal == null || player == null || player != Player.m_localPlayer || player.IsDead()
			|| Vector3.Distance(portal.transform.position, player.transform.position) > 6f)
		{
			return;
		}
		// Another animal, or items gone since the question: ask again
		if (!Same(agreed, Price(player)) || agreed.Any(e => Payable(player, e.Key).Sum(i => i.m_stack) < e.Value))
		{
			portal.Teleport(player);
			return;
		}
		Paying = true;
		try
		{
			portal.Teleport(player);
		}
		finally
		{
			Paying = false;
		}
		if (!player.IsTeleporting())
		{
			return; // blocked by Valheim (boss fight, cooldown): nothing is paid
		}
		foreach (KeyValuePair<string, int> cost in agreed)
		{
			int left = cost.Value;
			foreach (ItemDrop.ItemData item in Payable(player, cost.Key))
			{
				int take = Mathf.Min(left, item.m_stack);
				player.GetInventory().RemoveItem(item, take);
				left -= take;
				if (left <= 0)
				{
					break;
				}
			}
		}
	}
}

[HarmonyPatch(typeof(TeleportWorld), nameof(TeleportWorld.Teleport))]
internal static class PortalTollPatch
{
	private static bool Prefix(TeleportWorld __instance, Player player) => player == null || PortalToll.MayPass(__instance, player);
}
