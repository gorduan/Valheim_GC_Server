using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;
using GC.Shared;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using UnityEngine;

namespace GC.Server.Futtertrog;

/// <summary>
/// Futtertröge (Gorduan, 10.11.2026: „Futtertrog-Mod für den Server, wie eine Kiste, aber Tiere essen deren Inhalt, entsprechende
/// Stücke Fleisch oder Pflanzen. Es gibt kleine und große Futtertröge, kleine haben 2 Plätze, große 8. Futtertröge können wie
/// andere Objekte gleiches Essen aus benachbarten Truhen ziehen.“ Geklärt: automatisch aus Kisten in 10 m, nur das Futter, das
/// der Trog schon hat; eigene Low-Poly-Modelle).
///
/// Bauteile (Hammer → Möbel, an der Werkbank): kleiner Trog GC_FeedTrough_Small, 2 Plätze (2 × 1), 10 Holz; großer Trog
/// GC_FeedTrough_Large, seit 13.11.2026 4 Plätze (4 × 1, vorher 8), 10 Edelholz und 4 Bronzenägel. Beide aus Valheims Holzkiste (piece_chest_wood:
/// Haltbarkeit, Bau-, Treffer- und Öffnen-Effekte wie die Kiste); mit den eigenen Modellen (Assets\futtertrog_klein.gcm,
/// futtertrog_gross.gcm) fliegt das Kistenmodell raus und der Kollider kommt aus den Maßen des Modells. Fehlen die Modelle,
/// bleibt die Kiste, flacher und breiter gestreckt (Warnung im Log), damit sich alles schon testen lässt.
/// Modelle seit 13.11.2026 (Gorduan): kleiner Trog so groß wie die Holzkiste, Raufe mit Trog, nur Holz (Material der Holzkiste);
/// mittlerer Trog GC_FeedTrough_Medium, 2 Plätze (2 × 1), 10 Edelholz und 3 Kupfer: eine Fasshälfte 1,85 × 2 × 1 m am
/// Boden auf vier Keilen, Reifen aus dem Kupfer des Kupferbarrens (zweites Teilnetz); großer Trog 4,46 × 2,4 × 1,43 m, zwei halbe
/// Fässer auf Holzböcken (Material der baubaren Tonne piece_chest_barrel). Jedes Tier frisst nur am Trog seiner Größe (Sizes).
/// Blender: E:\Blender\Futtertrog.
///
/// Inhalt: nur Tierfutter, also alles, was irgendein Tier frisst (Futterlisten aller Vorlagen mit Monster-KI, dazu das Futter
/// von GC_Tierarten über GcHooks.SpeciesFoods). Gesperrt wird an Valheims Engstellen (Inventory.AddItem in allen drei
/// ItemData-Fassungen, Tausch in InventoryGrid.DropItem): Ziehen, Umschalt-Klick, Stapel ablegen und das Auto-Stapeln von
/// ValheimPlus laufen alle darüber. Gesperrt wird nur, was neu hineinkommt: Das Laden aus den Weltdaten (Container.Load →
/// Inventory.Load) geht durch dasselbe private AddItem(item, amount, x, y), und ein dort abgelehntes Item zerstört Valheim
/// (Review 10.11.2026). Solange der Container lädt (Container.m_loading), bleibt darum alles, was gespeichert ist, auch
/// Nicht-Futter (eingelegt, als die Regel aus war, oder Futter, das nur GC_Tierarten zu Futter machte).
/// ValheimPlus nimmt nie aus Trögen (VPlus), und GC_Kisten verbindet sie nicht (GcHooks.IsFeedTrough).
///
/// Server-Regel Enabled: aus = nicht mehr baubar, vorhandene Tröge sind gewöhnliche Kisten (kein Fressen, kein Nachfüllen,
/// keine Futter-Sperre).
/// </summary>
internal static class Troughs
{
	internal const string SmallPrefab = "GC_FeedTrough_Small";
	internal const string MediumPrefab = "GC_FeedTrough_Medium";
	internal const string LargePrefab = "GC_FeedTrough_Large";

	internal static ConfigEntry<bool> Enabled = null!;
	internal static ConfigEntry<float> SearchFactor = null!;
	internal static ConfigEntry<bool> RefillEnabled = null!;
	internal static ConfigEntry<float> RefillRange = null!;
	internal static ConfigEntry<bool> KeepOne = null!;
	internal static ConfigEntry<bool> SizeMatch = null!;
	internal static ManualLogSource Log = null!;

	private static readonly List<Piece> Pieces = new();
	private static readonly HashSet<string> FoodNames = new();
	private static ZNetScene? scannedFor;
	private static float hintUntil;

	/// <summary>Tröge wirken gerade (Server-Regel an, Stufe des Servers erlaubt).</summary>
	internal static bool On => Enabled.Value && GC.Server.ModTiere.Plugin.Module.Allowed; // seit 13.11.2026 Teil von GC_Tiere

	private sealed class Spec
	{
		public string Prefab = "";
		public string Model = "";
		public string Name = "";
		public int Width;
		public int Height;
		public RequirementConfig[] Requirements = Array.Empty<RequirementConfig>();

		/// <summary>Ohne eigenes Modell: so wird die Holzkiste gestreckt (breit, flach).</summary>
		public Vector3 ChestScale = Vector3.one;

		/// <summary>Valheim-Kiste, deren Material (Textur und Normalen) das Modell trägt; die UVs des Modells liegen auf ihrer
		/// Textur (Gorduan, 13.11.2026: „die Texturen sind viel zu wenig Valheim“; E:\Blender\Futtertrog\build_futtertrog.py, ATLANTEN).</summary>
		public string LookPrefab = "piece_chest_wood";

		/// <summary>Name des Materials in dieser Kiste (Anfang), z. B. woodchest oder ironchest.</summary>
		public string LookMaterial = "woodchest";

		/// <summary>Zweites Teilnetz mit eigenem Valheim-Material (z. B. Kupferreifen), leer = keins.</summary>
		public string ExtraModel = "";

		/// <summary>Woher das Material des zweiten Teilnetzes kommt: (Prefab, Materialname-Anfang), das erste vorhandene zählt.</summary>
		public (string Prefab, string Material)[] ExtraLooks = Array.Empty<(string, string)>();
	}

	private static readonly Spec[] Specs =
	{
		new()
		{
			Prefab = SmallPrefab, Model = "futtertrog_klein", Name = "gcft_small", Width = 2, Height = 1,
			Requirements = new[] { new RequirementConfig("Wood", 10, 0, true) }, ChestScale = new Vector3(1f, 0.6f, 0.8f),
		},
		new()
		{
			// Gorduan, 13.11.2026: „ein Fass vom größten, aber mit Kupferringen, liegt direkt auf dem Boden mit zwei Keilen“;
			// 10 Edelholz + 3 Kupfer. Holz: Material der Tonne; Reifen: Kupfer des Kupferbarrens („die Beschläge sollten
			// kupfern, nicht eisern aussehen“; Ausweiche: Zwergen-Kupfer).
			Prefab = MediumPrefab, Model = "futtertrog_mittel", Name = "gcft_medium", Width = 2, Height = 1, // Gorduan, 13.11.2026: 2 Fächer, 2 Plätze
			Requirements = new[] { new RequirementConfig("FineWood", 10, 0, true), new RequirementConfig("Copper", 3, 0, true) },
			ChestScale = new Vector3(1.6f, 0.6f, 1.2f), LookPrefab = "piece_chest_barrel", LookMaterial = "barrelplayer",
			ExtraModel = "futtertrog_mittel_kupfer",
			ExtraLooks = new[] { ("Copper", "copper"), ("piece_dvergr_wood_wall", "dvergr_copper") },
		},
		new()
		{
			Prefab = LargePrefab, Model = "futtertrog_gross", Name = "gcft_large", Width = 4, Height = 1, // Gorduan, 13.11.2026: 4 Fächer, 4 Plätze
			Requirements = new[] { new RequirementConfig("FineWood", 10, 0, true), new RequirementConfig("BronzeNails", 4, 0, true) },
			// zwei halbe Fässer (Gorduan, 13.11.2026): Material der baubaren Valheim-Tonne (barrelplayer_mat, barrel_d)
			ChestScale = new Vector3(2f, 0.6f, 1.2f), LookPrefab = "piece_chest_barrel", LookMaterial = "barrelplayer",
		},
	};

	internal static void Init(ConfigFile config, ManualLogSource log)
	{
		Log = log;
		const string section = "1 - Futtertrog";
		Enabled = Gc.BindSynced(config, section, "Enabled", true, "Gorduan, 10.11.2026: Futtertröge (klein: 2 Plätze, 10 Holz; mittel: 2 Plätze, 10 Edelholz, 3 Kupfer; groß: 4 Plätze, 10 Edelholz, 4 Bronzenägel; Werkbank) nur für Tierfutter. Hungrige Tiere fressen daraus wie vom Boden. Aus: nicht mehr baubar, vorhandene Tröge sind gewöhnliche Kisten.");
		SearchFactor = Gc.BindSynced(config, section, "SearchFactor", 1f, "Faktor auf Valheims Umkreis, in dem ein hungriges Tier Futter sucht (1 = so weit wie Futter am Boden). Mit GC_Futterfolge kommt dessen Reichweite dazu.", new AcceptableValueRange<float>(1f, 4f));
		RefillEnabled = Gc.BindSynced(config, section, "Refill", true, "Tröge füllen sich alle 10 Sekunden aus Kisten in der Nähe nach, nur mit dem Futter, das schon darin liegt oder lag.");
		RefillRange = Gc.BindSynced(config, section, "RefillRange", 10f, "So weit (Meter) dürfen die Kisten vom Trog entfernt stehen.", new AcceptableValueRange<float>(2f, 30f));
		KeepOne = Gc.BindSynced(config, section, "KeepOneInChest", true, "Nachfüllen lässt von jeder Sorte ein Stück in jeder Kiste (fürs Sortieren und Stapel ablegen, wie bei ValheimPlus mit GC_Kisten).");
		SizeMatch = Gc.BindSynced(config, section, "SizeMatch", true, "Gorduan, 13.11.2026: Jedes Tier frisst am Trog seiner Größe und an allen kleineren: kleine Tiere (Huhn, Hase, Nixe, alle Jungtiere) nur am kleinen, mittlere (Eber, Wolf, Hirsch, Robbe) am kleinen und mittleren, große (Lox, Asksvin, Bär, Aasbär) an allen; andere Tiere nach Körpergröße. Aus: jedes Tier an jedem Trog.");
		Enabled.SettingChanged += (_, _) => ApplyEnabled();
		PrefabManager.OnVanillaPrefabsAvailable += Create;
	}

	// ------------------------------------------------------------------ Bauteile

	private static void Create()
	{
		PrefabManager.OnVanillaPrefabsAvailable -= Create;
		GameObject? chest = PrefabManager.Instance.GetPrefab("piece_chest_wood");
		if (chest == null)
		{
			Log.LogError("Holzkiste (piece_chest_wood) fehlt: Futtertröge werden nicht erstellt.");
			return;
		}
		foreach (Spec spec in Specs)
		{
			try
			{
				Make(spec, ChestMaterial(spec.LookPrefab, spec.LookMaterial));
			}
			catch (Exception e)
			{
				Log.LogError($"{spec.Prefab} nicht angelegt: {e}");
			}
		}
		ApplyEnabled();
	}

	private static void Make(Spec spec, Material? wood)
	{
		GameObject? prefab = PrefabManager.Instance.CreateClonedPrefab(spec.Prefab, "piece_chest_wood");
		if (prefab == null)
		{
			Log.LogError($"{spec.Prefab}: piece_chest_wood ließ sich nicht kopieren.");
			return;
		}
		Container container = prefab.GetComponent<Container>();
		container.m_width = spec.Width;
		container.m_height = spec.Height;
		container.m_name = GcLoc.Get(spec.Name);
		Gcm? model = HasResource(spec.Model + ".gcm") ? Gcm.Read(spec.Model + ".gcm") : null;
		string look;
		if (model != null && wood != null)
		{
			look = UseModel(prefab, container, model, spec, wood);
		}
		else
		{
			// Modell noch nicht da (entsteht parallel): die Kiste, gestreckt, damit sich alles schon bauen und testen lässt
			prefab.transform.localScale = Vector3.Scale(prefab.transform.localScale, spec.ChestScale);
			look = "Holzkiste gestreckt";
			Log.LogWarning($"{spec.Prefab}: Modell {spec.Model}.gcm fehlt in der DLL, vorerst sieht der Trog aus wie eine gestreckte Holzkiste.");
		}
		prefab.AddComponent<Trough>();

		Piece piece = prefab.GetComponent<Piece>();
		piece.m_name = GcLoc.Get(spec.Name);
		piece.m_description = GcLoc.Get(spec.Name + "_desc");
		if (!Gc.IsHeadless)
		{
			piece.m_icon = Icon(prefab) ?? piece.m_icon;
		}
		PieceConfig config = new()
		{
			PieceTable = "_HammerPieceTable",
			Category = "Furniture",
			CraftingStation = "piece_workbench",
			Requirements = spec.Requirements,
		};
		PieceManager.Instance.AddPiece(new CustomPiece(prefab, true, config));
		Pieces.Add(piece);
		Log.LogInfo($"{spec.Prefab} angelegt: {spec.Width * spec.Height} Plätze, {look}, Werkbank, {string.Join(", ", spec.Requirements.Select(r => r.Amount + " " + r.Item))}.");
	}

	/// <summary>Eigenes Modell statt der Kiste (wie der Kleiderschrank): Kistenmodell und Kollider raus, Kollider aus den Maßen des Modells.
	/// Das Modell trägt das Material der Valheim-Kiste unverändert (Textur, Normalen, Shader), keine eigene Textur.</summary>
	private static string UseModel(GameObject prefab, Container container, Gcm model, Spec spec, Material material)
	{
		int layer = prefab.layer;
		foreach (Transform child in prefab.transform.Cast<Transform>().ToList())
		{
			UnityEngine.Object.DestroyImmediate(child.gameObject);
		}
		foreach (Collider collider in prefab.GetComponents<Collider>())
		{
			UnityEngine.Object.DestroyImmediate(collider);
		}
		Mesh mesh = model.ToMesh(spec.Prefab);
		GameObject visual = new("new") { layer = layer };
		visual.transform.SetParent(prefab.transform, false);
		visual.AddComponent<MeshFilter>().sharedMesh = mesh;
		visual.AddComponent<MeshRenderer>().sharedMaterial = material;
		Bounds bounds = mesh.bounds;
		string extraLook = "";
		if (spec.ExtraModel.Length > 0)
		{
			Gcm? extra = HasResource(spec.ExtraModel + ".gcm") ? Gcm.Read(spec.ExtraModel + ".gcm") : null;
			Material? extraMaterial = FindMaterial(spec.ExtraLooks);
			if (extra != null && extraMaterial != null)
			{
				Mesh extraMesh = extra.ToMesh(spec.Prefab + "_" + spec.ExtraModel);
				GameObject part = new(spec.ExtraModel) { layer = layer };
				part.transform.SetParent(visual.transform, false); // Kind von „new“: WearNTear zeigt es mit an
				part.AddComponent<MeshFilter>().sharedMesh = extraMesh;
				part.AddComponent<MeshRenderer>().sharedMaterial = extraMaterial;
				bounds.Encapsulate(extraMesh.bounds);
				extraLook = " + " + extraMaterial.name;
			}
			else
			{
				Log.LogWarning($"{spec.Prefab}: Teilnetz {spec.ExtraModel}.gcm oder sein Material fehlt, der Trog erscheint ohne.");
			}
		}
		BoxCollider box = prefab.AddComponent<BoxCollider>();
		box.center = bounds.center;
		box.size = bounds.size;
		container.m_open = null; // Deckel der Kiste: gibt es nicht mehr
		container.m_closed = null;
		WearNTear? wear = prefab.GetComponent<WearNTear>();
		if (wear != null)
		{
			wear.m_new = visual;
			wear.m_worn = visual;
			wear.m_broken = visual;
			wear.m_wet = null; // zeigte auf Teile der Kiste
			wear.m_fragmentRoots = null; // Splitter aus dem eigenen Modell statt aus den gelöschten Teilen der Kiste
		}
		Vector3 size = bounds.size;
		return $"eigenes Modell {size.x:0.##} × {size.y:0.##} × {size.z:0.##} m, Material {material.name}{extraLook}";
	}

	/// <summary>Erstes vorhandene Material aus (Prefab, Materialname-Anfang), null wenn keins da ist.</summary>
	private static Material? FindMaterial((string Prefab, string Material)[] looks)
	{
		foreach ((string prefabName, string materialName) in looks)
		{
			GameObject? owner = PrefabManager.Instance.GetPrefab(prefabName);
			Material? found = owner == null ? null : owner.GetComponentsInChildren<Renderer>(true)
				.SelectMany(r => r.sharedMaterials)
				.FirstOrDefault(m => m != null && m.name.StartsWith(materialName, StringComparison.OrdinalIgnoreCase));
			if (found != null)
			{
				return found;
			}
			Log.LogWarning($"Material {materialName} in {prefabName} nicht gefunden.");
		}
		return null;
	}

	/// <summary>Material einer Valheim-Kiste (Shader Custom/Piece) nach Namensanfang, nicht der abgeschaltete Schneeboden.
	/// Fehlt die Kiste oder ihr Material, nimmt der Trog das der Holzkiste (UVs passen dann nicht ganz, aber es bleibt Holz).</summary>
	private static Material? ChestMaterial(string prefabName, string materialName)
	{
		GameObject? chest = PrefabManager.Instance.GetPrefab(prefabName);
		Material? found = chest == null ? null : chest.GetComponentsInChildren<MeshRenderer>(true)
			.Select(r => r.sharedMaterial)
			.FirstOrDefault(m => m != null && m.name.StartsWith(materialName, StringComparison.OrdinalIgnoreCase));
		if (found == null)
		{
			Log.LogWarning($"Material {materialName} in {prefabName} nicht gefunden, nehme das der Holzkiste.");
			if (prefabName != "piece_chest_wood")
			{
				return ChestMaterial("piece_chest_wood", "woodchest");
			}
		}
		return found;
	}

	/// <summary>Eingebettete Dateien aus Assets\ dieser Mod (in der Paket-DLL liegen die aller Mods des Pakets).</summary>
	private static IEnumerable<string> Assets()
	{
		string prefix = typeof(GC.Server.ModTiere.Plugin).Namespace + ".Assets."; // Modelle in Mods\Tiere\Assets
		return typeof(Troughs).Assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
	}

	private static bool HasResource(string file) => Assets().Any(n => n.EndsWith("." + file, StringComparison.OrdinalIgnoreCase));

	private static Sprite? Icon(GameObject prefab)
	{
		try
		{
			return RenderManager.Instance.Render(new RenderManager.RenderRequest(prefab) { Width = 128, Height = 128, Rotation = Quaternion.Euler(20f, 205f, 0f) });
		}
		catch (Exception e)
		{
			Log.LogWarning($"Symbol für {prefab.name} nicht erzeugt: {e.Message}");
			return null;
		}
	}

	/// <summary>Bauen nur, solange die Server-Regel an ist; Gebautes bleibt.</summary>
	private static void ApplyEnabled()
	{
		foreach (Piece piece in Pieces)
		{
			if (piece != null)
			{
				piece.m_enabled = Enabled.Value;
			}
		}
	}

	// ------------------------------------------------------------------ Futter

	/// <summary>
	/// Frisst irgendein Tier dieses Item? Futterlisten aller Vorlagen mit Monster-KI (wie GC_Tiere), dazu das Futter von
	/// GC_Tierarten. Einmal je Welt (ZNetScene) zusammengestellt.
	/// </summary>
	internal static bool IsFood(ItemDrop.ItemData? item) => item?.m_shared != null && IsFoodName(item.m_shared.m_name);

	internal static bool IsFoodName(string name)
	{
		ZNetScene? scene = ZNetScene.instance;
		if (scene != null && scene != scannedFor)
		{
			scannedFor = scene;
			Scan(scene);
		}
		return FoodNames.Contains(name);
	}

	/// <summary>Futter nach Prefab-Name (z. B. „RawMeat“), für die gemerkten Plätze eines Trogs.</summary>
	internal static bool IsFoodPrefab(string prefab)
	{
		ItemDrop? drop = ItemPrefab(prefab);
		return drop != null && IsFood(drop.m_itemData);
	}

	internal static ItemDrop? ItemPrefab(string prefab)
	{
		GameObject? go = ObjectDB.instance != null && prefab.Length > 0 ? ObjectDB.instance.GetItemPrefab(prefab) : null;
		return go != null ? go.GetComponent<ItemDrop>() : null;
	}

	private static void Scan(ZNetScene scene)
	{
		FoodNames.Clear();
		foreach (GameObject prefab in scene.m_prefabs)
		{
			MonsterAI? ai = prefab != null ? prefab.GetComponent<MonsterAI>() : null;
			if (ai == null || ai.m_consumeItems == null)
			{
				continue;
			}
			foreach (ItemDrop food in ai.m_consumeItems)
			{
				if (food != null && food.m_itemData?.m_shared != null)
				{
					FoodNames.Add(food.m_itemData.m_shared.m_name);
				}
			}
		}
		int vanilla = FoodNames.Count;
		foreach (string name in GcHooks.GetSpeciesFoods())
		{
			FoodNames.Add(name);
		}
		Log.LogInfo($"Futtertrog: {FoodNames.Count} Sorten Tierfutter ({vanilla} aus Valheims Futterlisten, {FoodNames.Count - vanilla} von GC_Tierarten).");
	}

	/// <summary>
	/// Kommt dieses Item nicht in dieses Inventar? Nur Futtertröge (solange die Regel an ist) und nur Nicht-Futter. Hat der eigene
	/// Spieler den Trog gerade offen, sagt eine Meldung warum.
	/// </summary>
	internal static bool Refuses(Inventory? inventory, ItemDrop.ItemData? item)
	{
		if (inventory == null || item == null || Trough.ByInventory.Count == 0 || !Trough.ByInventory.TryGetValue(inventory, out Trough trough) || !On)
		{
			return false;
		}
		if ((trough.Box != null && trough.Box.m_loading) || IsFood(item))
		{
			return false; // Gespeichertes bleibt beim Laden immer (Valheim zerstörte ein abgelehntes Item), nur Neues wird gesperrt
		}
		InventoryGui? gui = InventoryGui.instance;
		if (gui != null && gui.m_currentContainer != null && gui.m_currentContainer.GetInventory() == inventory && Time.time > hintUntil)
		{
			hintUntil = Time.time + 1f;
			Gc.Center(GcLoc.Get("gcft_only_food"));
		}
		return true;
	}

	// ------------------------------------------------------------------ Takt

	/// <summary>Jedes Bild: Nachfüllen (je Trog alle 10 s) und Aufräumen der Tiere (alle 5 s).</summary>
	internal static void Tick()
	{
		if (ZNet.instance == null || ZNetScene.instance == null)
		{
			return;
		}
		TroughResizePatch.Drop(); // weniger Plätze seit 13.11.2026: Übriges beim Besitzer fallen lassen
		Futtertrog.Refill.Tick();
		Feeding.Tick();
	}
}

// ---------------------------------------------------------------------- Nur Futter in den Trog

/// <summary>Umschalt-Klick, Stapel ablegen, Auto-Stapeln anderer Mods: Inventory.AddItem(item).</summary>
[HarmonyPatch(typeof(Inventory), nameof(Inventory.AddItem), new[] { typeof(ItemDrop.ItemData) })]
internal static class TroughAddPatch
{
	[HarmonyPriority(Priority.High)]
	private static bool Prefix(Inventory __instance, ItemDrop.ItemData item, ref bool __result)
	{
		if (!Troughs.Refuses(__instance, item))
		{
			return true;
		}
		__result = false;
		return false;
	}
}

/// <summary>Ablegen an einen bestimmten Platz: Inventory.AddItem(item, pos).</summary>
[HarmonyPatch(typeof(Inventory), nameof(Inventory.AddItem), new[] { typeof(ItemDrop.ItemData), typeof(Vector2i) })]
internal static class TroughAddAtPatch
{
	[HarmonyPriority(Priority.High)]
	private static bool Prefix(Inventory __instance, ItemDrop.ItemData item, ref bool __result)
	{
		if (!Troughs.Refuses(__instance, item))
		{
			return true;
		}
		__result = false;
		return false;
	}
}

/// <summary>
/// Ziehen auf einen Platz und MoveItemToThis mit Menge (auch MoveAll): das private Inventory.AddItem(item, amount, x, y). Auch
/// Inventory.Load läuft hier durch; beim Laden sperrt Troughs.Refuses nie (ein abgelehntes Item zerstörte Valheim).
/// </summary>
[HarmonyPatch(typeof(Inventory), nameof(Inventory.AddItem), new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(int), typeof(int), typeof(bool) })]
internal static class TroughAddAmountPatch
{
	[HarmonyPriority(Priority.High)]
	private static bool Prefix(Inventory __instance, ItemDrop.ItemData item, ref bool __result)
	{
		if (!Troughs.Refuses(__instance, item))
		{
			return true;
		}
		__result = false;
		return false;
	}
}

/// <summary>
/// Tauschen beim Ziehen (InventoryGrid.DropItem): Valheim nimmt das gezogene Item erst aus seinem Inventar und legt dann beide
/// um. Lehnte der Trog eins davon erst dabei ab, wäre es weg. Darum hier vorher prüfen, beide Richtungen: Nicht-Futter in den
/// Trog, und ein Tausch, der Nicht-Futter aus dem Inventar in den Trog brächte.
/// </summary>
[HarmonyPatch(typeof(InventoryGrid), nameof(InventoryGrid.DropItem))]
internal static class TroughSwapPatch
{
	[HarmonyPriority(Priority.First)]
	private static bool Prefix(InventoryGrid __instance, Inventory fromInventory, ItemDrop.ItemData item, Vector2i pos, ref bool __result)
	{
		Inventory? to = __instance.GetInventory();
		if (to == null || fromInventory == null || item == null || to == fromInventory)
		{
			return true;
		}
		ItemDrop.ItemData? there = to.GetItemAt(pos.x, pos.y);
		if (Troughs.Refuses(to, item) || (there != null && there != item && Troughs.Refuses(fromInventory, there)))
		{
			__result = false;
			return false;
		}
		return true;
	}
}
