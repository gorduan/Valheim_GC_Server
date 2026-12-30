using System;
using System.Collections.Generic;
using System.Reflection;
using GC.Shared;
using HarmonyLib;

namespace GC.Server.Futtertrog;

/// <summary>
/// ValheimPlus nimmt nie aus Futtertrögen (Review 10.11.2026). V+ entnimmt aus Kisten, ohne sie zu besitzen
/// (InventoryAssistant.RemoveItemFromChest ändert die Liste und speichert mit ConveyContainerToNetwork): Am Trog schrieben dann
/// zwei Spiele denselben Inhalt (Futter doppelt oder weg), die Kochstelle briete Tierfutter, und beim Besitzer hielte der Trog
/// eine V+-Entnahme für eine Änderung von Hand (der Platz wäre vergessen). Die Kochstelle prüft nur HaveItem, entnimmt und legt
/// ein neues Stück auf, auch wenn nichts entnommen wurde: Darum fliegen Tröge schon aus den Kistenlisten, nicht erst bei der
/// Entnahme.
///  * GetNearbyChests (Craft from Chest, Kochstelle, Feuer, Zählen; auch GC_Kisten und GC_Vorratsleiste über V+) und
///    GetNearbyChestsForMachine (Schmelze, Gärbottich, Bienenstock …): ohne Tröge. Ausnahme: das Auto-Stapeln von V+
///    (AutoStackSweep.Start). Es legt nur hinein, als Besitzer nach Valheims Übergabe (RPC_RequestStack), und die Futter-Sperre
///    gilt dabei; Futter darf so weiter in den Trog.
///  * GetNearbyChestItems, GetNearbyChestItemsByContainerList: ohne die Items von Trögen; RemoveItemFromChest (beide Fassungen)
///    entnimmt aus Trögen nichts. Doppelt abgesichert, falls eine Liste an der Kistensuche vorbei entsteht.
/// Wie bei GC_Schloesser: nur mit V+, per Reflection, jede Einhängung für sich, V+-Parameter über ihre Position (__0).
/// </summary>
internal static class VPlus
{
	/// <summary>Über 0, solange das Auto-Stapeln von V+ seine Kisten sucht.</summary>
	private static int stacking;

	internal static void Apply(Harmony harmony)
	{
		if (!Gc.VPlusLoaded)
		{
			return;
		}
		int total = 0;
		int active = 0;
		void Hook(Type? type, string name, Type[]? args, string? prefix = null, string? postfix = null, string? finalizer = null)
		{
			total++;
			if (type != null && Try(harmony, Find(type, name, args), type.Name + "." + name, First(prefix), Last(postfix), Last(finalizer)))
			{
				active++;
			}
		}
		try
		{
			Type? assistant = AccessTools.TypeByName("ValheimPlus.InventoryAssistant");
			Hook(assistant, "GetNearbyChests", null, postfix: nameof(WithoutTroughs));
			Hook(assistant, "GetNearbyChestsForMachine", null, postfix: nameof(WithoutTroughs));
			Hook(assistant, "GetNearbyChestItems", null, postfix: nameof(WithoutTroughItems));
			Hook(assistant, "GetNearbyChestItemsByContainerList", null, postfix: nameof(WithoutTroughItems));
			Hook(assistant, "RemoveItemFromChest", new[] { typeof(Container), typeof(ItemDrop.ItemData), typeof(int) }, prefix: nameof(NothingFromTrough));
			Hook(assistant, "RemoveItemFromChest", new[] { typeof(Container), typeof(string), typeof(int) }, prefix: nameof(NothingFromTrough));
			// Fehlt das (ältere V+), sieht auch das Auto-Stapeln keine Tröge: sicher, nur ohne Futter-Stapeln in Tröge
			Hook(AccessTools.TypeByName("ValheimPlus.GameClasses.AutoStackSweep"), "Start", null, prefix: nameof(StackEnter), finalizer: nameof(StackLeave));
		}
		catch (Exception e)
		{
			Troughs.Log.LogWarning($"Futtertrog/ValheimPlus: Einhängen abgebrochen: {e.Message}");
		}
		string text = $"Futtertrog/ValheimPlus: {active} von {total} Einhängungen aktiv, V+ nimmt nie aus Trögen.";
		if (active == total)
		{
			Troughs.Log.LogInfo(text);
		}
		else
		{
			Troughs.Log.LogWarning(text + " An den fehlenden Stellen (Warnungen oben) könnte V+ aus Trögen nehmen.");
		}
	}

	private static readonly string[] OtherMods = { "gorduan.gc.kisten", "gorduan.gc.schloesser" };

	/// <summary>Listen-Filter nach denen von GC_Kisten (Gebäude-Menü, verbundene Kisten, Priorität Last): Tröge kommen nie wieder dazu.</summary>
	private static HarmonyMethod? Last(string? name) =>
		name == null ? null : new HarmonyMethod(typeof(VPlus), name) { priority = Priority.Last, after = OtherMods };

	/// <summary>
	/// Entnahme-Sperre vor GC_Kisten (Ein Stück bleibt) und GC_Schloesser (rotes Schloss, entnimmt dort selbst): Beide sehen
	/// dann __runOriginal = false und lassen den Trog in Ruhe.
	/// </summary>
	private static HarmonyMethod? First(string? name) =>
		name == null ? null : new HarmonyMethod(typeof(VPlus), name) { priority = Priority.First, before = OtherMods };

	private static void StackEnter(out bool __state)
	{
		stacking++;
		__state = true;
	}

	private static void StackLeave(bool __state)
	{
		if (__state)
		{
			stacking = Math.Max(0, stacking - 1);
		}
	}

	private static void WithoutTroughs(ref List<Container> __result)
	{
		if (stacking == 0 && __result != null && __result.Count > 0 && Trough.All.Count > 0)
		{
			__result.RemoveAll(Trough.Is);
		}
	}

	private static void WithoutTroughItems(ref List<ItemDrop.ItemData> __result)
	{
		if (__result == null || __result.Count == 0 || Trough.All.Count == 0)
		{
			return;
		}
		HashSet<ItemDrop.ItemData> inTroughs = new();
		foreach (Trough trough in Trough.All)
		{
			if (trough != null && trough.Valid)
			{
				inTroughs.UnionWith(trough.Inventory.GetAllItems());
			}
		}
		if (inTroughs.Count > 0)
		{
			__result.RemoveAll(inTroughs.Contains);
		}
	}

	/// <summary>V+ RemoveItemFromChest(Container chest, …, int amount): aus einem Trog nichts (vor GC_Kisten und GC_Schloesser).</summary>
	private static bool NothingFromTrough(Container __0, ref int __result)
	{
		if (!Trough.Is(__0))
		{
			return true;
		}
		__result = 0;
		return false;
	}

	// ------------------------------------------------------------------ Einhängen (wie VppPatch in GC_Schloesser und GC_Kisten)

	private static MethodInfo? Find(Type type, string name, Type[]? args)
	{
		try
		{
			return args == null ? AccessTools.Method(type, name) : AccessTools.Method(type, name, args);
		}
		catch (Exception e)
		{
			Troughs.Log.LogWarning($"Futtertrog/ValheimPlus: {type.Name}.{name} nicht eindeutig ({e.Message}).");
			return null;
		}
	}

	/// <summary>Einhängen, nachdem Position, Typ und Rückgabewert (__result) zur V+-Methode geprüft sind. false = nicht eingehängt.</summary>
	private static bool Try(Harmony harmony, MethodInfo? target, string what, HarmonyMethod? prefix, HarmonyMethod? postfix, HarmonyMethod? finalizer)
	{
		if (target == null)
		{
			Troughs.Log.LogWarning($"Futtertrog/ValheimPlus: {what} nicht gefunden, nicht eingehängt.");
			return false;
		}
		foreach (HarmonyMethod? handler in new[] { prefix, postfix, finalizer })
		{
			string? problem = handler?.method != null ? Mismatch(target, handler.method) : null;
			if (problem != null)
			{
				Troughs.Log.LogWarning($"Futtertrog/ValheimPlus: {what} passt nicht ({problem}), nicht eingehängt.");
				return false;
			}
		}
		try
		{
			harmony.Patch(target, prefix: prefix, postfix: postfix, finalizer: finalizer);
			return true;
		}
		catch (Exception e)
		{
			Troughs.Log.LogWarning($"Futtertrog/ValheimPlus: {what} konnte nicht eingehängt werden: {e.Message}");
			foreach (HarmonyMethod? handler in new[] { prefix, postfix, finalizer })
			{
				if (handler?.method == null)
				{
					continue;
				}
				try
				{
					harmony.Unpatch(target, handler.method); // halb eingetragene Einhängung wieder entfernen
				}
				catch
				{
					// war nicht eingetragen
				}
			}
			return false;
		}
	}

	private static string? Mismatch(MethodInfo target, MethodInfo handler)
	{
		ParameterInfo[] original = target.GetParameters();
		foreach (ParameterInfo parameter in handler.GetParameters())
		{
			string name = parameter.Name ?? "";
			Type type = parameter.ParameterType.IsByRef ? parameter.ParameterType.GetElementType()! : parameter.ParameterType;
			if (name == "__result")
			{
				if (target.ReturnType != type)
				{
					return $"Rückgabe {target.ReturnType.Name} statt {type.Name}";
				}
			}
			else if (name.StartsWith("__", StringComparison.Ordinal) && int.TryParse(name.Substring(2), out int index))
			{
				if (index >= original.Length)
				{
					return $"Parameter {index} fehlt";
				}
				Type have = original[index].ParameterType.IsByRef ? original[index].ParameterType.GetElementType()! : original[index].ParameterType;
				if (have != type)
				{
					return $"Parameter {index} ist {have.Name} statt {type.Name}";
				}
			}
		}
		return null;
	}
}
