using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace GC.Server.Futtertrog;

/// <summary>
/// Weniger Plätze (Gorduan, 13.11.2026: klein 2, mittel 2, groß 4 statt 2 / 4 / 8). Valheim verwirft beim Laden, was auf einem Platz
/// liegt, den es nicht mehr gibt (Inventory.AddItem prüft die Grenzen). Darum ist das Raster eines Trogs beim Laden kurz größer;
/// danach rückt, was außerhalb liegt, auf einen Stapel derselben Sorte oder einen freien Platz. Was dann noch übrig ist, fällt beim
/// Besitzer neben dem Trog zu Boden, einen Takt später über RemoveItem, damit Valheim das Entfernen speichert (sonst läge es nach
/// dem nächsten Laden wieder im Trog und fiele noch einmal). Andere Spiele lassen es liegen, bis der Besitzer gespeichert hat.
/// Container.Load läuft erst in CheckForChanges, also nach Trough.Awake: Trough.ByInventory kennt das Inventar dann schon.
/// </summary>
[HarmonyPatch]
internal static class TroughResizePatch
{
	private const int LoadWidth = 8;
	private const int LoadHeight = 4;

	/// <summary>Beide Fassungen von Inventory.Load (mit und ohne zweiten Parameter) laden je für sich.</summary>
	private static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
		AccessTools.GetDeclaredMethods(typeof(Inventory)).Where(m => m.Name == nameof(Inventory.Load) && m.GetParameters().Length >= 1
			&& m.GetParameters()[0].ParameterType == typeof(ZPackage));

	/// <summary>Was nicht mehr in den Trog passt: der Besitzer lässt es im nächsten Takt fallen (Drop).</summary>
	private static readonly List<KeyValuePair<Trough, ItemDrop.ItemData>> Overflow = new();

	private static void Prefix(Inventory __instance, out Vector2i __state)
	{
		__state = new Vector2i(-1, -1);
		if (Trough.ByInventory.Count == 0 || !Trough.ByInventory.ContainsKey(__instance))
		{
			return;
		}
		__state = new Vector2i(__instance.m_width, __instance.m_height);
		__instance.m_width = Mathf.Max(__instance.m_width, LoadWidth);
		__instance.m_height = Mathf.Max(__instance.m_height, LoadHeight);
	}

	private static Exception? Finalizer(Exception? __exception, Inventory __instance, Vector2i __state)
	{
		if (__state.x < 0)
		{
			return __exception;
		}
		int width = __state.x;
		int height = __state.y;
		__instance.m_width = width;
		__instance.m_height = height;
		try
		{
			List<ItemDrop.ItemData> outside = __instance.m_inventory.Where(i => i.m_gridPos.x >= width || i.m_gridPos.y >= height).ToList();
			foreach (ItemDrop.ItemData item in outside)
			{
				foreach (ItemDrop.ItemData other in __instance.m_inventory)
				{
					if (item.m_stack <= 0)
					{
						break;
					}
					if (other == item || other.m_gridPos.x >= width || other.m_gridPos.y >= height || !other.IsSameType(item))
					{
						continue;
					}
					int move = Mathf.Min(other.m_shared.m_maxStackSize - other.m_stack, item.m_stack);
					if (move > 0)
					{
						other.m_stack += move;
						item.m_stack -= move;
					}
				}
				if (item.m_stack <= 0)
				{
					__instance.m_inventory.Remove(item);
					continue;
				}
				Vector2i free = __instance.FindEmptySlot(true);
				if (free.x >= 0)
				{
					item.m_gridPos = free;
				}
				else if (Trough.ByInventory.TryGetValue(__instance, out Trough trough))
				{
					Overflow.Add(new KeyValuePair<Trough, ItemDrop.ItemData>(trough, item));
				}
			}
			if (outside.Count > 0)
			{
				__instance.UpdateTotalWeight();
				Troughs.Log.LogInfo($"Trog mit weniger Plätzen geladen: {outside.Count} Stapel umgeräumt, {Overflow.Count} passen nicht mehr hinein.");
			}
		}
		catch (Exception e)
		{
			Feeding.Report(e);
		}
		return __exception;
	}

	/// <summary>Jeden Takt (Troughs.Tick): Übriges beim Besitzer neben dem Trog fallen lassen; Valheim speichert das Entfernen.</summary>
	internal static void Drop()
	{
		if (Overflow.Count == 0)
		{
			return;
		}
		KeyValuePair<Trough, ItemDrop.ItemData>[] pending = Overflow.ToArray();
		Overflow.Clear();
		foreach (KeyValuePair<Trough, ItemDrop.ItemData> entry in pending)
		{
			Trough trough = entry.Key;
			ItemDrop.ItemData item = entry.Value;
			try
			{
				if (trough == null || !trough.Valid || !trough.View!.IsOwner() || !trough.Inventory.m_inventory.Contains(item))
				{
					continue;
				}
				Vector3 at = trough.Center + Vector3.up * 1.5f;
				ItemDrop.DropItem(item, item.m_stack, at, Quaternion.identity);
				Trough.Internal++;
				try
				{
					trough.Inventory.RemoveItem(item);
				}
				finally
				{
					Trough.Internal--;
				}
			}
			catch (Exception e)
			{
				Feeding.Report(e);
			}
		}
	}
}
