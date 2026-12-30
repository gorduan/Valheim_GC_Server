using System.Collections.Generic;
using UnityEngine;

namespace GC.Server.Futtertrog;

/// <summary>
/// Tiergröße passt zum Trog (Gorduan, 13.11.2026: „unterschiedlich große Tiere essen aus unterschiedlichen Größen“, dann: „kleine Tiere
/// können immer aus dem kleinen essen, größere aber auch aus dem kleineren, nur nicht umgekehrt“): ein Tier frisst am Trog seiner
/// Größe und an allen kleineren. Server-Regel, standardmäßig an.
///   klein  – Huhn, Hase, Nixe und alle Jungtiere, bis sie ausgewachsen sind (Küken, Ferkel, Welpen, Lox-Kalb, Bärenjunges …)
///   mittel – Eber, Wolf, Hirsch, Robbe
///   groß   – Lox, Asksvin, Bär, Unbjørn
/// Tiere anderer Mods nach Körpergröße (Radius der Kapsel mal Skalierung): unter 0,45 m klein, unter 1 m mittel, sonst groß;
/// vermessen: Huhn 0,34, Eber 0,50, Wolf 0,65, Asksvin 1,08, Bär 1,32, Lox 1,50 (E:\Blender\Futtertrog\referenz\valheim_masse.md).
/// </summary>
internal static class Sizes
{
	internal const int Small = 0;
	internal const int Medium = 1;
	internal const int Large = 2;

	private static readonly Dictionary<string, int> Kinds = new()
	{
		{ "Hen", Small }, { "Hare", Small }, { "Neck", Small },
		{ "Boar", Medium }, { "Wolf", Medium }, { "Deer", Medium }, { "Seal", Medium },
		{ "Lox", Large }, { "Asksvin", Large }, { "Bjorn", Large }, { "Unbjorn", Large },
	};

	/// <summary>Jungtiere (Valheims und die von GC_Tierarten), auch falls ihnen Growup einmal fehlt.</summary>
	private static readonly HashSet<string> Young = new()
	{
		"Chicken", "Boar_piggy", "Wolf_cub", "Lox_Calf", "Asksvin_hatchling", "Moose_calf",
		"GC_Bjorn_Cub", "GC_Neck_Young", "GC_Deer_Fawn", "GC_Hare_Kit", "GC_Seal_Pup",
	};

	/// <summary>Größe des Trogs nach seinem Prefab.</summary>
	internal static int OfTrough(string prefab) => prefab switch
	{
		Troughs.SmallPrefab => Small,
		Troughs.MediumPrefab => Medium,
		_ => Large,
	};

	/// <summary>Größe des Tiers: Jungtier klein, sonst nach Art, sonst nach Körpergröße.</summary>
	internal static int OfAnimal(Character animal)
	{
		string prefab = Utils.GetPrefabName(animal.gameObject);
		if (Young.Contains(prefab) || animal.GetComponent<Growup>() != null)
		{
			return Small;
		}
		if (Kinds.TryGetValue(prefab, out int kind))
		{
			return kind;
		}
		float radius = animal.GetRadius();
		return radius < 0.45f ? Small : radius < 1f ? Medium : Large;
	}
}
