using System.Collections.Generic;
using GC.Shared;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;

namespace GC.Server.Souls;

/// <summary>
/// Aussehen des Seelensteins. Am Boden bleibt die Vorlage (Valheims Schwarzer Kern), in der Hand („attach“, von Valheim beim
/// Ausrüsten an die Hand gehängt) eine verkleinerte Kopie ihres Netzes. Ein eigenes Low-Poly-Modell (Valheim-Stil, Runen
/// leuchten mit Tier darin) ersetzt das später.
/// </summary>
internal static class SoulModel
{
	private const float HandSize = 0.09f; // Meter, größte Kante in der Hand
	/// <summary>Geisterhaftes Blau (Valheims Geistschaden, Irrlichter): unterscheidet den Stein vom Schwarzen Kern.</summary>
	private static readonly Color Tint = new(0.45f, 0.75f, 1f, 1f);
	private static readonly Color Glow = new(0.25f, 0.55f, 1f, 1f);

	internal static void Dress(GameObject prefab)
	{
		if (prefab.transform.Find("attach") != null)
		{
			return;
		}
		if (!Gc.IsHeadless)
		{
			Recolor(prefab);
		}
		MeshFilter? source = null;
		foreach (MeshFilter filter in prefab.GetComponentsInChildren<MeshFilter>(true))
		{
			if (filter.sharedMesh != null && filter.GetComponent<MeshRenderer>() != null)
			{
				source = filter;
				break;
			}
		}
		GameObject attach = new("attach");
		attach.SetActive(false); // Valheim schaltet die Kopie in der Hand ein
		attach.transform.SetParent(prefab.transform, false);
		if (source == null || Gc.IsHeadless)
		{
			return;
		}
		Mesh mesh = source.sharedMesh;
		Bounds bounds = mesh.bounds;
		float size = Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z);
		float scale = size > 0.0001f ? HandSize / size : 1f;
		GameObject model = new("model");
		model.transform.SetParent(attach.transform, false);
		model.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
		model.transform.localScale = Vector3.one * scale;
		model.transform.localPosition = new Vector3(0f, -0.02f, 0.03f) - model.transform.localRotation * (bounds.center * scale);
		model.AddComponent<MeshFilter>().sharedMesh = mesh;
		model.AddComponent<MeshRenderer>().sharedMaterials = source.GetComponent<MeshRenderer>().sharedMaterials;
	}

	/// <summary>Eigene Kopien der Materialien der Vorlage, blau getönt und leuchtend (der Schwarze Kern selbst bleibt unverändert).</summary>
	private static void Recolor(GameObject prefab)
	{
		Dictionary<Material, Material> copies = new();
		foreach (Renderer renderer in prefab.GetComponentsInChildren<Renderer>(true))
		{
			Material[] materials = renderer.sharedMaterials;
			for (int i = 0; i < materials.Length; i++)
			{
				Material? original = materials[i];
				if (original == null)
				{
					continue;
				}
				if (!copies.TryGetValue(original, out Material copy))
				{
					copy = new Material(original) { name = original.name + "_GC_Soul" };
					if (copy.HasProperty("_Color"))
					{
						copy.SetColor("_Color", copy.GetColor("_Color") * Tint);
					}
					if (copy.HasProperty("_EmissionColor"))
					{
						copy.EnableKeyword("_EMISSION");
						copy.SetColor("_EmissionColor", Glow * 0.8f);
					}
					copies[original] = copy;
				}
				materials[i] = copy;
			}
			renderer.sharedMaterials = materials;
		}
		foreach (Light light in prefab.GetComponentsInChildren<Light>(true))
		{
			light.color = Glow;
		}
	}

	/// <summary>Symbol aus dem Modell (Jötunn-RenderManager), sonst das der Vorlage.</summary>
	internal static Sprite? Icon(GameObject prefab)
	{
		if (Gc.IsHeadless)
		{
			return null;
		}
		try
		{
			Quaternion rotation = Quaternion.Euler(20f, 35f, 0f);
			return RenderManager.Instance.Render(new RenderManager.RenderRequest(prefab) { Width = 128, Height = 128, Rotation = rotation });
		}
		catch (System.Exception e)
		{
			SoulStones.Log.LogWarning($"Seelenstein: Symbol nicht gerendert, es bleibt das der Vorlage: {e.Message}");
			return null;
		}
	}
}

/// <summary>Seelenstein am Gegenstandsständer: Valheim kopiert dort „attach“, ohne es einzuschalten (wie bei Leine und Pfeife).</summary>
[HarmonyPatch(typeof(ItemStand), "SetVisualItem")]
internal static class SoulItemStandPatch
{
	private static void Postfix(ItemStand __instance)
	{
		GameObject? visual = __instance.m_visualItem;
		ItemDrop.ItemData? shown = __instance.m_visualItemDrop != null ? __instance.m_visualItemDrop.m_itemData : null;
		if (visual != null && !visual.activeSelf && SoulStones.IsStone(shown))
		{
			visual.SetActive(true);
		}
	}
}
