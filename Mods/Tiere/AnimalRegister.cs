using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using GC.Shared;
using UnityEngine;

namespace GC.Server.Leash;

/// <summary>
/// The server's list "player → animals" (Gorduan, 30.12.2026). It is read from the animals themselves, so it can never disagree with
/// the world: every 10 minutes and on request the server walks over all objects, a part per frame, keeps the result and writes it
/// to BepInEx/config/GC_Tierbesitzer_(world).csv. Players ask for their own animals with "gc_tiere" (also "/gc_tiere" in the chat).
/// Animals inside a soulstone are not in the world and therefore not listed.
/// </summary>
internal static class AnimalRegister
{
	private const string AskRpc = "GC_AnimalListAsk";
	private const string ListRpc = "GC_AnimalList";
	private const float Interval = 600f;
	private const float Fresh = 30f;
	private const int PerFrame = 20000;
	private const int MaxRows = 60;

	private struct Row
	{
		public long Owner;
		public string OwnerName;
		public string Animal;
		public string Kind;
		public int Stars;
		public int Level;
		public Vector3 Position;
	}

	private static List<Row> rows = new();
	private static readonly Dictionary<int, string> Kinds = new();
	private static readonly HashSet<long> Waiting = new();
	private static float scannedAt;
	private static float nextScan;
	private static bool scanning;
	private static Terminal? output;

	internal static void RegisterRpcs()
	{
		ZRoutedRpc.instance?.Register(AskRpc, RPC_Ask);
		ZRoutedRpc.instance?.Register<ZPackage>(ListRpc, RPC_List);
		rows = new List<Row>();
		Kinds.Clear();
		Waiting.Clear();
		scanning = false;
		scannedAt = float.NegativeInfinity;
		nextScan = Time.time + 60f;
	}

	/// <summary>Every frame, also on the dedicated server.</summary>
	internal static void Tick()
	{
		if (Owners.Enabled.Value && !scanning && Time.time >= nextScan && ZNet.instance != null && ZNet.instance.IsServer() && ZNetScene.instance != null)
		{
			Start();
		}
	}

	private static void Start()
	{
		scanning = true;
		nextScan = Time.time + Interval;
		ZNet.instance.StartCoroutine(Scan());
	}

	private static IEnumerator Scan()
	{
		if (Kinds.Count == 0)
		{
			foreach (GameObject prefab in ZNetScene.instance.m_prefabs)
			{
				if (prefab != null && prefab.GetComponent<Tameable>() != null && prefab.GetComponent<Character>() is Character character)
				{
					Kinds[prefab.name.GetStableHashCode()] = character.m_name;
				}
			}
		}
		List<Row> found = new();
		ZDO[] all = ZDOMan.instance.m_objectsByID.Values.ToArray();
		for (int i = 0; i < all.Length; i++)
		{
			if (i % PerFrame == PerFrame - 1)
			{
				yield return null;
			}
			ZDO zdo = all[i];
			if (zdo == null || !zdo.IsValid() || !Kinds.TryGetValue(zdo.GetPrefab(), out string kind) || !zdo.GetBool(ZDOVars.s_tamed) || Owners.OwnerOf(zdo) == 0L)
			{
				continue;
			}
			found.Add(new Row
			{
				Owner = Owners.OwnerOf(zdo), OwnerName = Owners.OwnerName(zdo), Animal = zdo.GetString(ZDOVars.s_tamedName, ""), Kind = kind,
				Stars = Mathf.Max(0, zdo.GetInt(ZDOVars.s_level, 1) - 1), Level = Mathf.FloorToInt(zdo.GetFloat(Care.LevelHash, 0f)), Position = zdo.GetPosition(),
			});
		}
		rows = found;
		scannedAt = Time.time;
		scanning = false;
		Save();
		foreach (long session in Waiting)
		{
			Answer(session);
		}
		Waiting.Clear();
	}

	private static void Save()
	{
		try
		{
			string world = string.Concat(ZNet.instance.GetWorldName().Select(c => Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c));
			StringBuilder sb = new("player_id;player;animal;kind;stars;level;x;z\r\n");
			foreach (Row row in rows.OrderBy(r => r.OwnerName, StringComparer.Ordinal).ThenBy(r => r.Owner).ThenBy(r => r.Kind, StringComparer.Ordinal))
			{
				sb.Append(row.Owner).Append(';').Append(Cell(row.OwnerName)).Append(';').Append(Cell(row.Animal)).Append(';').Append(row.Kind.TrimStart('$')).Append(';')
					.Append(row.Stars).Append(';').Append(row.Level).Append(';').Append(row.Position.x.ToString("0", CultureInfo.InvariantCulture)).Append(';')
					.Append(row.Position.z.ToString("0", CultureInfo.InvariantCulture)).Append("\r\n");
			}
			File.WriteAllText(Path.Combine(BepInEx.Paths.ConfigPath, "GC_Tierbesitzer_" + world + ".csv"), sb.ToString(), new UTF8Encoding(true));
		}
		catch (Exception e) when (e is IOException or UnauthorizedAccessException)
		{
			Plugin.Log.LogInfo($"Tierbesitzer: Liste nicht geschrieben ({e.Message}).");
		}
	}

	/// <summary>One cell of the table: no separators and no formulas for spreadsheet programs.</summary>
	private static string Cell(string text)
	{
		text = text.Replace(';', ' ').Replace('\n', ' ').Replace('\r', ' ').Replace('"', ' ');
		return text.Length > 0 && "=+-@".IndexOf(text[0]) >= 0 ? "'" + text : text;
	}

	private static void RPC_Ask(long sender)
	{
		if (ZNet.instance == null || !ZNet.instance.IsServer() || !Owners.Enabled.Value)
		{
			return;
		}
		if (!scanning && Time.time - scannedAt < Fresh)
		{
			Answer(sender);
			return;
		}
		Waiting.Add(sender);
		if (!scanning)
		{
			Start();
		}
	}

	private static void Answer(long session)
	{
		long id = Care.PlayerIdOfSession(session);
		List<Row> own = rows.Where(r => r.Owner == id && id != 0L).OrderBy(r => r.Kind, StringComparer.Ordinal).ThenByDescending(r => r.Level).ToList();
		ZPackage pkg = new();
		pkg.Write(own.Count);
		pkg.Write(Mathf.Min(own.Count, MaxRows));
		foreach (Row row in own.Take(MaxRows))
		{
			pkg.Write(row.Animal);
			pkg.Write(row.Kind);
			pkg.Write(row.Stars);
			pkg.Write(row.Level);
			pkg.Write(row.Position);
		}
		ZRoutedRpc.instance.InvokeRoutedRPC(session, ListRpc, pkg);
	}

	internal static void Ask(Terminal? context)
	{
		output = context;
		ZRoutedRpc.instance?.InvokeRoutedRPC(ZRoutedRpc.instance.GetServerPeerID(), AskRpc);
	}

	private static void RPC_List(long sender, ZPackage pkg)
	{
		Player? local = Player.m_localPlayer;
		Terminal? terminal = output != null ? output : global::Console.instance;
		if (local == null || terminal == null || ZRoutedRpc.instance == null || sender != ZRoutedRpc.instance.GetServerPeerID())
		{
			return;
		}
		int total = pkg.ReadInt();
		int count = Mathf.Clamp(pkg.ReadInt(), 0, MaxRows);
		terminal.AddString(GcLoc.Get("gcow_list_head", total));
		for (int i = 0; i < count; i++)
		{
			string animal = pkg.ReadString();
			string kind = Localization.instance.Localize(pkg.ReadString());
			int stars = pkg.ReadInt();
			int level = pkg.ReadInt();
			float distance = Utils.DistanceXZ(local.transform.position, pkg.ReadVector3());
			terminal.AddString(GcLoc.Get("gcow_list_row", animal.Length > 0 ? animal + " (" + kind + ")" : kind, stars, level, Mathf.RoundToInt(distance)));
		}
		if (terminal is Chat chat)
		{
			chat.m_hideTimer = 0f; // keep the chat open to read
		}
	}
}

/// <summary>"gc_tiere": your animals in this world with stars, level and distance.</summary>
internal sealed class AnimalListCommand : Jotunn.Entities.ConsoleCommand
{
	public override string Name => "gc_tiere";

	public override string Help => "GC_Server: list your tamed animals (stars, level, distance)";

	public override void Run(string[] args) => AnimalRegister.Ask(null);

	public override void Run(string[] args, Terminal context) => AnimalRegister.Ask(context);
}
