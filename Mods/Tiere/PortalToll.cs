using System;
using System.Collections.Generic;
using System.Linq;
using GC.Shared;
using HarmonyLib;
using UnityEngine;

namespace GC.Server.Leash;

/// <summary>
/// Gorduan, 30.12.2026: Taking animals through a portal costs coins: the rarer the animal and the more stars it has, the more. The
/// portal asks first, or names what is missing. Young animals are free, dungeon entrances too, and an animal inside a soulstone
/// travels free on purpose (that is what the stone is for).
/// </summary>
internal static class PortalToll
{
	/// <summary>Adult prefab → coins without stars; every star costs the same again. Prefabs not listed here (young, animals of other mods) are free.</summary>
	internal const string DefaultPrices = "Boar=10, Hen=10, Neck=10, Deer=20, Bjorn=40, Wolf=50, Lox=100, Unbjorn=150, Hare=150, Asksvin=200, Moose=300, Seal=300";

	private static readonly Dictionary<string, int> Prices = new();
	private static string? parsed;

	/// <summary>The player has agreed: the next Teleport goes through.</summary>
	internal static bool Paying;

	private static void Parse()
	{
		string text = Plugin.PortalPrices.Value;
		if (text == parsed)
		{
			return;
		}
		parsed = text;
		Prices.Clear();
		foreach (string entry in text.Split(','))
		{
			string[] pair = entry.Split('=');
			if (pair.Length == 2 && int.TryParse(pair[1].Trim(), out int coins) && coins is >= 0 and <= 100000)
			{
				Prices[pair[0].Trim()] = coins;
			}
			else if (entry.Trim().Length > 0)
			{
				Plugin.Log.LogWarning($"PortalPrices: „{entry.Trim()}“ ist nicht lesbar (Prefab=Münzen).");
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
		int sum = 0;
		foreach (Link link in Links.Active)
		{
			if (link.Holder == player && link.Animal != null && !link.Animal.IsDead()
				&& Prices.TryGetValue(Utils.GetPrefabName(link.Animal.gameObject), out int coins))
			{
				sum += coins * Mathf.Max(1, link.Animal.GetLevel()); // level 1 = no star
			}
		}
		ItemDrop? item = ObjectDB.instance.GetItemPrefab("Coins")?.GetComponent<ItemDrop>();
		if (sum > 0 && item != null)
		{
			price[item.m_itemData.m_shared.m_name] = sum;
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
		// Another animal, or coins gone since the question: ask again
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
