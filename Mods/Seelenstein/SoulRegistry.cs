using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;

namespace GC.Server.Souls;

/// <summary>
/// Seelen-Liste beim Server: welche Seele wann zurückgekehrt ist (Tod eines beschworenen Tiers) und wie das Tier beim Tod war.
/// Der Stein kann dann überall liegen (Inventar, Kiste, bei einem Spieler, der gerade nicht da ist), deshalb merkt sich der
/// Server beides, bis der Stein es abholt. Gespeichert in einem unsichtbaren Weltobjekt (GC_SoulRegistry, wie GC_Field der
/// Felder) weit außerhalb der Welt, damit kein Spieler in der Nähe ist und der Server es besitzt; es wird mit der Welt
/// gespeichert. Globale Schlüssel gingen auch, schreiben aber jeden Eintrag in die Spielerprofile (Valheims bekannte
/// Weltschlüssel).
///
/// Review 07.11.2026: Der Stand beim Tod reist mit (sonst käme beim nächsten Beschwören das Tier vom Einfangen zurück, mit
/// einem längst abgenommenen Sattel oder einer schon geborenen Trächtigkeit), und das Weltobjekt trägt sein Prefab (sonst
/// fände der Server es nach einem Neustart nicht wieder und alle offenen Todesmeldungen wären weg).
///
/// Nachrichten: GC_SoulDied (Besitzer des toten Tiers → Server: Seele, Todeszeit, Tier), GC_SoulAsk (Spieler → Server),
/// GC_SoulForget (Stein hat die Seele abgeholt → Server), GC_SoulState (Server → alle bzw. den Fragenden: Todeszeit oder 0,
/// dazu das Tier).
/// </summary>
internal static class SoulRegistry
{
	internal const string RegistryPrefab = "GC_SoulRegistry";
	private const string RpcDied = "GC_SoulDied";
	private const string RpcAsk = "GC_SoulAsk";
	private const string RpcForget = "GC_SoulForget";
	private const string RpcState = "GC_SoulState";
	private const float AskEvery = 10f;
	private static readonly int DeadHash = "gc_souls_dead".GetStableHashCode();
	private static readonly int PrefabHash = RegistryPrefab.GetStableHashCode();
	private static readonly Vector3 Place = new(10900f, 0f, 10900f); // außerhalb der Weltscheibe (Radius 10 500 m)

	/// <summary>
	/// Was der Server zu einer Seele weiß: Todeszeit (Weltzeit-Ticks), das Tier beim Tod (ZDO.Serialize, kann fehlen) und seine
	/// Anzeige (Name, Sterne, Tierpflege-Stufe; Review 07.11.2026: sonst zeigte der Stein nach Aufwachsen oder Verwandlung noch
	/// das Junge oder den Bären).
	/// </summary>
	internal sealed class Death
	{
		public long Died;
		public byte[]? Data;
		public string Name = "";
		public int Stars;
		public int Care;
		/// <summary>Slaughtered: the soul does not return, the stone crumbles (Gorduan, 30.12.2026). Sent as care -1.</summary>
		public bool Final => Care < 0;
	}

	/// <summary>Beim Spieler: Seele → Tod, wie der Server ihn gemeldet hat.</summary>
	internal static readonly Dictionary<string, Death> Known = new();
	private static readonly Dictionary<string, float> AskedAt = new();
	/// <summary>Beim Spieler: offene Fragen „lebt die Seele noch?“ (Antwort: lebt, Todeszeit oder 0) mit Zeitpunkt der Frage.</summary>
	private static readonly Dictionary<string, (System.Action<bool, long> Answer, float At)> AliveAsked = new();
	private const string RpcAlive = "GC_SoulAlive";
	private const string RpcAliveAnswer = "GC_SoulAliveAnswer";
	private static ZDOID registryId = ZDOID.None;
	private static bool prefabCreated;

	internal static void CreatePrefab()
	{
		if (prefabCreated)
		{
			return;
		}
		prefabCreated = true;
		GameObject prefab = PrefabManager.Instance.CreateEmptyPrefab(RegistryPrefab, true);
		ZNetView view = prefab.GetComponent<ZNetView>();
		view.m_persistent = true;
		PrefabManager.Instance.AddPrefab(prefab);
	}

	internal static void RegisterRpcs()
	{
		Known.Clear();
		AskedAt.Clear();
		AliveAsked.Clear();
		registryId = ZDOID.None;
		ZRoutedRpc rpc = ZRoutedRpc.instance;
		rpc.Register<string, long, ZPackage>(RpcDied, OnDied);
		rpc.Register<string>(RpcAsk, OnAsk);
		rpc.Register<string, long>(RpcForget, OnForget);
		rpc.Register<string, long, ZPackage>(RpcState, OnState);
		rpc.Register<string>(RpcAlive, OnAlive);
		rpc.Register<string, bool, long>(RpcAliveAnswer, OnAliveAnswer);
		SoulEnd.RegisterRpcs();
	}

	private static string DataKey(string soul) => "gc_soul_dead_" + soul;

	// ------------------------------------------------------------------ beim Spieler

	/// <summary>
	/// Beim Besitzer des sterbenden Tiers: Seele, Todeszeit und das Tier, wie es jetzt ist, an den Server. Paket: Name, Sterne,
	/// Tierpflege-Stufe, dann das ZDO als Bytes.
	/// </summary>
	internal static void ReportDeath(string soul, string name, int stars, int care, byte[] animal)
	{
		if (ZRoutedRpc.instance == null || ZNet.instance == null)
		{
			return;
		}
		ZPackage pkg = new();
		pkg.Write(name);
		pkg.Write(stars);
		pkg.Write(care);
		pkg.Write(animal);
		ZRoutedRpc.instance.InvokeRoutedRPC(RpcDied, soul, ZNet.instance.GetTime().Ticks, pkg);
	}

	/// <summary>
	/// Beim Server fragen, ob das Tier dieser Seele noch irgendwo in der Welt ist (Review 07.11.2026: ein Spieler kennt nur die
	/// Objekte in seiner Nähe, der Server alle). answer(lebt, Todeszeit oder 0) kommt mit seiner Antwort.
	/// </summary>
	internal static void AskAlive(string soul, System.Action<bool, long> answer)
	{
		if (ZRoutedRpc.instance == null)
		{
			return;
		}
		AliveAsked[soul] = (answer, Time.time);
		ZRoutedRpc.instance.InvokeRoutedRPC(RpcAlive, soul);
	}

	private static void OnAliveAnswer(long sender, string soul, bool alive, long died)
	{
		if (!FromServer(sender) || !AliveAsked.TryGetValue(soul, out var asked))
		{
			return;
		}
		AliveAsked.Remove(soul);
		if (Time.time - asked.At > 10f)
		{
			return; // zu spät, der Spieler hat längst etwas anderes getan
		}
		asked.Answer(alive, died);
	}

	/// <summary>Beim Server nachfragen, ob die Seele zurückgekehrt ist (höchstens alle zehn Sekunden je Seele, außer erzwungen).</summary>
	internal static void Ask(string soul, bool force)
	{
		if (ZRoutedRpc.instance == null)
		{
			return;
		}
		float now = Time.time;
		if (!force && AskedAt.TryGetValue(soul, out float at) && now - at < AskEvery)
		{
			return;
		}
		AskedAt[soul] = now;
		ZRoutedRpc.instance.InvokeRoutedRPC(RpcAsk, soul);
	}

	/// <summary>
	/// Die Seele mit dieser Todeszeit ist abgeholt (oder die Meldung war veraltet). Review 07.11.2026: Der Server löscht nur,
	/// wenn sein Eintrag dieselbe Todeszeit hat; sonst löschte ein veraltetes Vergessen einen inzwischen echten Tod.
	/// </summary>
	internal static void Forget(string soul, long died)
	{
		Known.Remove(soul);
		ZRoutedRpc.instance?.InvokeRoutedRPC(RpcForget, soul, died);
	}

	/// <summary>Only the server keeps the list, so only its answers count (Codex review 30.12.2026).</summary>
	private static bool FromServer(long sender) => ZRoutedRpc.instance != null && sender == ZRoutedRpc.instance.GetServerPeerID();

	private static void OnState(long sender, string soul, long died, ZPackage animal)
	{
		if (!FromServer(sender))
		{
			return;
		}
		if (died <= 0L)
		{
			Known.Remove(soul);
			return;
		}
		Death death = new() { Died = died };
		try
		{
			if (animal != null && animal.Size() > 0)
			{
				death.Name = animal.ReadString();
				death.Stars = animal.ReadInt();
				death.Care = animal.ReadInt();
				byte[] data = animal.ReadByteArray();
				death.Data = data.Length > 0 ? data : null;
			}
		}
		catch (System.Exception e)
		{
			SoulStones.Log.LogWarning($"Seelenstein: Todesmeldung nicht lesbar ({e.GetBaseException().Message}), der Stein behält das Tier vom Einfangen.");
			death = new Death { Died = died };
		}
		Known[soul] = death;
		SoulActions.CheckReturns(); // Steine im eigenen Inventar holen ihre Seele gleich ab
	}

	// ------------------------------------------------------------------ beim Server

	private static bool IsServer => ZNet.instance != null && ZNet.instance.IsServer();

	private static void OnDied(long sender, string soul, long died, ZPackage animal)
	{
		if (!IsServer || soul.Length == 0)
		{
			return;
		}
		// Codex review 30.12.2026: only the game that owns the living animal may report its death. A rejected report loses
		// nothing: the stone finds the animal gone and brings it back as captured (SoulActions.RescueIfGone)
		if (Find(soul) is not ZDO dying || dying.GetOwner() != sender)
		{
			SoulStones.Log.LogWarning($"Seelenstein: Todesmeldung von Sitzung {sender} abgelehnt (das Tier gehört ihr nicht).");
			return;
		}
		// the server's own clock, not the sender's: a date far ahead would lock the stone for good
		ZNet.instance.StartCoroutine(AcceptWhenGone(dying.m_uid, soul, ZNet.instance.GetTime().Ticks, animal != null ? animal.GetArray() : System.Array.Empty<byte>()));
	}

	private const float GoneSeconds = 30f;

	/// <summary>
	/// Codex review 30.12.2026: a death counts only once the animal has really left the world (Valheim removes it right after the
	/// report). As long as it lives, nothing reaches the stone.
	/// </summary>
	private static IEnumerator AcceptWhenGone(ZDOID animal, string soul, long died, byte[] data)
	{
		float until = Time.time + GoneSeconds;
		while (ZDOMan.instance != null && ZDOMan.instance.GetZDO(animal) != null)
		{
			if (Time.time > until)
			{
				SoulStones.Log.LogWarning("Seelenstein: Todesmeldung verworfen, das Tier lebt noch.");
				yield break;
			}
			yield return null;
		}
		if (IsServer && ZDOMan.instance != null)
		{
			Accept(soul, died, data);
		}
	}

	private static void Accept(string soul, long died, byte[] data)
	{
		ZDO? zdo = Registry();
		if (zdo == null)
		{
			return;
		}
		Dictionary<string, long> dead = Load(zdo);
		dead[soul] = died;
		Own(zdo);
		Save(zdo, dead);
		if (data.Length > 0)
		{
			zdo.Set(DataKey(soul).GetStableHashCode(), data);
		}
		else
		{
			zdo.RemoveByteArray(DataKey(soul).GetStableHashCode());
		}
		ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, RpcState, soul, died, new ZPackage(data));
	}

	private static void OnAsk(long sender, string soul)
	{
		if (!IsServer)
		{
			return;
		}
		ZDO? zdo = Registry();
		long died = zdo != null && Load(zdo).TryGetValue(soul, out long at) ? at : 0L;
		byte[] data = died > 0L && zdo != null ? zdo.GetByteArray(DataKey(soul).GetStableHashCode()) ?? System.Array.Empty<byte>() : System.Array.Empty<byte>();
		ZRoutedRpc.instance.InvokeRoutedRPC(sender, RpcState, soul, died, new ZPackage(data));
	}

	private static void OnForget(long sender, string soul, long died)
	{
		if (!IsServer)
		{
			return;
		}
		ZDO? zdo = Registry();
		if (zdo == null)
		{
			return;
		}
		Dictionary<string, long> dead = Load(zdo);
		if (!dead.TryGetValue(soul, out long known) || known != died)
		{
			return; // inzwischen ein neuerer Tod (oder schon vergessen): nichts löschen
		}
		dead.Remove(soul);
		Own(zdo);
		Save(zdo, dead);
		zdo.RemoveByteArray(DataKey(soul).GetStableHashCode());
		ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, RpcState, soul, 0L, new ZPackage());
	}

	/// <summary>At the server: the stone is destroyed, nobody will fetch this soul any more.</summary>
	internal static void Drop(string soul)
	{
		if (Registry() is not ZDO zdo)
		{
			return;
		}
		Dictionary<string, long> dead = Load(zdo);
		if (dead.Remove(soul))
		{
			Own(zdo);
			Save(zdo, dead);
			zdo.RemoveByteArray(DataKey(soul).GetStableHashCode());
		}
	}

	/// <summary>At the server: the animal with this soul, anywhere in the world.</summary>
	internal static ZDO? Find(string soul)
	{
		foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
		{
			if (zdo.GetString(SoulActions.SoulHash, "") == soul)
			{
				return zdo;
			}
		}
		return null;
	}

	/// <summary>Beim Server: Lebt ein Tier mit dieser Seele irgendwo in der Welt (er kennt alle Objekte)? Dazu die Todeszeit oder 0.</summary>
	private static void OnAlive(long sender, string soul)
	{
		if (!IsServer || ZDOMan.instance == null)
		{
			return;
		}
		bool alive = Find(soul) != null;
		ZDO? registry = Registry();
		long died = registry != null && Load(registry).TryGetValue(soul, out long at) ? at : 0L;
		ZRoutedRpc.instance.InvokeRoutedRPC(sender, RpcAliveAnswer, soul, alive, died);
	}

	/// <summary>
	/// Das Weltobjekt der Liste (beim Server): einmal je Sitzung in der Welt gesucht, sonst gleich angelegt, danach über seine
	/// ID (Review 07.11.2026: so durchsucht nicht jede Nachfrage alle Objekte der Welt, solange noch keins da ist).
	/// </summary>
	private static ZDO? Registry()
	{
		ZDOMan? man = ZDOMan.instance;
		if (man == null)
		{
			return null;
		}
		if (registryId != ZDOID.None && man.GetZDO(registryId) is ZDO known)
		{
			return known;
		}
		foreach (ZDO zdo in man.m_objectsByID.Values)
		{
			if (zdo.GetPrefab() == PrefabHash)
			{
				registryId = zdo.m_uid;
				return zdo;
			}
		}
		ZDO created = man.CreateNewZDO(Place, PrefabHash);
		created.SetPrefab(PrefabHash); // CreateNewZDO setzt das Prefab nicht: ohne fände der Server es nach dem Neustart nicht
		created.Persistent = true;
		registryId = created.m_uid;
		return created;
	}

	private static void Own(ZDO zdo)
	{
		if (!zdo.IsOwner())
		{
			zdo.SetOwner(ZDOMan.GetSessionID());
		}
	}

	private static Dictionary<string, long> Load(ZDO zdo)
	{
		Dictionary<string, long> dead = new();
		foreach (string part in zdo.GetString(DeadHash, "").Split(';'))
		{
			int at = part.IndexOf('=');
			if (at > 0 && long.TryParse(part.Substring(at + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long died))
			{
				dead[part.Substring(0, at)] = died;
			}
		}
		return dead;
	}

	private static void Save(ZDO zdo, Dictionary<string, long> dead)
	{
		StringBuilder text = new();
		foreach (KeyValuePair<string, long> entry in dead.OrderBy(e => e.Value))
		{
			if (text.Length > 0)
			{
				text.Append(';');
			}
			text.Append(entry.Key).Append('=').Append(entry.Value.ToString(CultureInfo.InvariantCulture));
		}
		zdo.Set(DeadHash, text.ToString());
	}
}

/// <summary>Bei jedem Spielstart die Nachrichten der Seelen-Liste anmelden (Server und Spieler).</summary>
[HarmonyPatch(typeof(Game), nameof(Game.Start))]
internal static class SoulGameStartPatch
{
	private static void Postfix() => SoulRegistry.RegisterRpcs();
}
