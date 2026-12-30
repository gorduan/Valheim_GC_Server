using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using BepInEx.Configuration;
using GC.Shared;
using UnityEngine;

namespace GC.Server.Leash;

/// <summary>
/// Animal owners (Gorduan, 30.12.2026). Every tamed animal belongs to one player; the owner is stored in the animal itself, so it
/// survives portals, restarts, growing up and the soulstone.
///  * First owner: whose food tamed it. Young animals belong to the breeder. Animals from before belong to whoever fed them last,
///    without a feeder to the first one who feeds or pets them.
///  * Affection 0 to 100 per player and animal: feeding +5, petting +10, with the pauses of Animal Care. At 100 the animal changes
///    its owner. Care by the owner lowers everybody else's affection by the same amount.
///  * Nobody gains affection while the owner is offline, and guild members of the owner never do.
///  * An animal bound to a soulstone cannot be won over; it belongs to whoever summons it from the stone. (A second stone could
///    not take it, and releasing the bond would duplicate the animal.)
///  * Leash, whistle and an empty soulstone only work on your own animals and those of your guild.
/// Everything is written by the network owner of the animal; petting and gifts reach it by RPC.
/// </summary>
internal static class Owners
{
	internal static ConfigEntry<bool> Enabled = null!;

	internal static readonly int OwnerHash = "gc_owner_id".GetStableHashCode();
	internal static readonly int NameHash = "gc_owner_name".GetStableHashCode();
	/// <summary>Guild of the owner, stored as ID + 1 (0 = none); same key in the player and in the animal.</summary>
	internal static readonly int GuildHash = "gc_owner_guild".GetStableHashCode();
	/// <summary>Platform account of the owner: tells him from another player with the same character name.</summary>
	private static readonly int UserHash = "gc_owner_user".GetStableHashCode();
	private static readonly int HeartsHash = "gc_owner_hearts".GetStableHashCode();
	private static readonly int SoulHash = "gc_soul_id".GetStableHashCode();

	internal const float Goal = 100f;
	internal const float FeedPoints = 5f;
	internal const float PetPoints = 10f;
	private const float GiftRange = 5f;
	private const int MaxHearts = 8;
	private const float PetRange = 15f;
	private const string PetRpc = "GC_AnimalPet";
	private const string GiftRpc = "GC_AnimalGift";
	private const string NoteRpc = "GC_AnimalOwnerNote";
	private static readonly string[] Notes = { "gcow_msg_won", "gcow_msg_lost", "gcow_msg_got", "gcow_msg_gave" };

	private static ZDOID giftAnimal;
	private static long giftTo;
	private static float giftUntil;

	private struct Heart
	{
		public long Id;
		public float Points;
		public string Name;
	}

	internal static void Init(ConfigFile config)
	{
		Enabled = Gc.BindSynced(config, "Tierbesitzer", "Enabled", true, "Jedes zahme Tier gehört einem Spieler; Leine, Pfeife und Seelenstein wirken nur bei eigenen Tieren und denen der Gilde. Füttern und Streicheln kann ein Tier überzeugen.");
		GcHooks.AnimalRefusal = zdo => Player.m_localPlayer != null && !MayUse(Player.m_localPlayer, zdo) ? Refusal(zdo) : null;
		GcHooks.AnimalAllowed = MayUse;
		GcHooks.AnimalSummoned = (zdo, player) =>
		{
			// Gorduan, 30.12.2026: a stone can be handed on with its animal, also within the guild: whoever summons it owns it
			if (Enabled.Value && OwnerOf(zdo) != player.GetPlayerID())
			{
				SetOwner(zdo, player.GetPlayerID());
			}
		};
	}

	internal static void RegisterRpcs()
	{
		ZRoutedRpc.instance?.Register<ZDOID>(PetRpc, RPC_Pet);
		ZRoutedRpc.instance?.Register<ZDOID, long>(GiftRpc, RPC_Gift);
		ZRoutedRpc.instance?.Register<string, string, string>(NoteRpc, RPC_Note);
		giftUntil = 0f;
	}

	// ------------------------------------------------------------------ Owner

	/// <summary>Player ID of the owner, 0 = nobody. Animals from before this feature: whoever fed them last.</summary>
	internal static long OwnerOf(ZDO zdo)
	{
		long owner = zdo.GetLong(OwnerHash, 0L);
		return owner != 0L ? owner : zdo.GetLong(Care.FeederIdHash, 0L);
	}

	/// <summary>Name to show: the player if around, else the stored one.</summary>
	internal static string OwnerName(ZDO zdo)
	{
		string name = NameOf(OwnerOf(zdo));
		return name.Length > 0 ? name : zdo.GetString(NameHash, "");
	}

	/// <summary>May this player use leash, whistle and soulstone on the animal? Own, of the guild, or nobody's.</summary>
	internal static bool MayUse(Player player, ZDO zdo)
	{
		if (!Enabled.Value)
		{
			return true;
		}
		long owner = OwnerOf(zdo);
		if (owner == 0L || owner == player.GetPlayerID())
		{
			return true;
		}
		int guild = player == Player.m_localPlayer ? GcGuildInfo.OwnGuildId() + 1 : GuildOf(player.GetPlayerID());
		return guild > 0 && guild == GuildOfOwner(zdo, owner);
	}

	internal static string Refusal(ZDO zdo)
	{
		string name = OwnerName(zdo);
		return name.Length > 0 ? GcLoc.Get("gcow_refused", name) : GcLoc.Get("gcow_refused_unknown");
	}

	internal static void SetOwner(ZDO zdo, long id)
	{
		zdo.Set(OwnerHash, id);
		zdo.Set(NameHash, NameOf(id));
		zdo.Set(UserHash, UserOf(id));
		zdo.Set(GuildHash, GuildOf(id));
		zdo.Set(HeartsHash, "");
	}

	/// <summary>
	/// Once per second at the network owner (Care.Tick): settle animals from before this feature and keep name and guild of the
	/// owner up to date while he is around.
	/// </summary>
	internal static void Refresh(ZDO zdo)
	{
		if (!Enabled.Value)
		{
			return;
		}
		Settle(zdo);
		long owner = zdo.GetLong(OwnerHash, 0L);
		ZDO? player = PlayerZdo(owner);
		if (player == null)
		{
			return;
		}
		string name = player.GetString(ZDOVars.s_playerName, "");
		if (name.Length > 0 && zdo.GetString(NameHash, "") != name)
		{
			zdo.Set(NameHash, name);
		}
		string user = UserOf(owner);
		if (user.Length > 0 && zdo.GetString(UserHash, "") != user)
		{
			zdo.Set(UserHash, user);
		}
		int guild = player.GetInt(GuildHash, 0);
		if (zdo.GetInt(GuildHash, 0) != guild)
		{
			zdo.Set(GuildHash, guild);
		}
	}

	/// <summary>Writes the last feeder of an older animal as its owner, before somebody else feeds it.</summary>
	internal static void Settle(ZDO zdo)
	{
		if (Enabled.Value && zdo.GetLong(OwnerHash, 0L) == 0L && zdo.GetLong(Care.FeederIdHash, 0L) is long feeder && feeder != 0L)
		{
			SetOwner(zdo, feeder);
		}
	}

	/// <summary>The animal has just been tamed: it belongs to whoever fed it, else to the nearest player.</summary>
	internal static void OnTamed(Character animal, ZDO zdo)
	{
		if (!Enabled.Value || Care.Summoned(animal))
		{
			return;
		}
		long id = zdo.GetLong(Care.FeederIdHash, 0L);
		if (id == 0L)
		{
			Player? near = Player.GetClosestPlayer(animal.transform.position, 30f);
			id = near != null ? near.GetPlayerID() : 0L;
		}
		if (id != 0L)
		{
			SetOwner(zdo, id);
		}
	}

	/// <summary>Growing up or turning into an Unbjørn: owner and affection move along.</summary>
	internal static void Copy(ZDO from, ZDO to)
	{
		long owner = from.GetLong(OwnerHash, 0L);
		if (owner == 0L)
		{
			return;
		}
		to.Set(OwnerHash, owner);
		to.Set(NameHash, from.GetString(NameHash, ""));
		to.Set(UserHash, from.GetString(UserHash, ""));
		to.Set(GuildHash, from.GetInt(GuildHash, 0));
		to.Set(HeartsHash, from.GetString(HeartsHash, ""));
	}

	/// <summary>Owner of a newborn: the breeder (whose food the mother ate last), else the owner of the mother.</summary>
	internal static long OfYoung(ZDO mother)
	{
		long breeder = mother.GetLong(Care.FeederIdHash, 0L);
		return breeder != 0L ? breeder : OwnerOf(mother);
	}

	// ------------------------------------------------------------------ Affection

	/// <summary>Care by a player, at the network owner of the animal.</summary>
	internal static void AddCare(Tameable tame, long id, float points)
	{
		ZNetView? view = tame.m_nview;
		Character? animal = tame.m_character;
		if (!Enabled.Value || id == 0L || animal == null || view == null || !view.IsValid() || !view.IsOwner() || !animal.IsTamed() || Care.Summoned(animal) || Illusions.IsIllusion(animal))
		{
			return;
		}
		ZDO zdo = view.GetZDO();
		Settle(zdo);
		long owner = OwnerOf(zdo);
		if (owner == 0L)
		{
			SetOwner(zdo, id);
			return;
		}
		List<Heart> hearts = Read(zdo);
		if (id == owner)
		{
			if (hearts.Count > 0)
			{
				Write(zdo, hearts.Select(h => new Heart { Id = h.Id, Name = h.Name, Points = h.Points - points }));
			}
			return;
		}
		int guild = GuildOf(id);
		if ((guild > 0 && guild == GuildOfOwner(zdo, owner)) || zdo.GetString(SoulHash, "").Length > 0 || !Online(owner, zdo))
		{
			return; // guild members never take it over, a soulstone keeps it, nobody is robbed while offline
		}
		float sum = points;
		int index = hearts.FindIndex(h => h.Id == id);
		if (index >= 0)
		{
			sum += hearts[index].Points;
			hearts.RemoveAt(index);
		}
		if (sum < Goal)
		{
			hearts.Add(new Heart { Id = id, Points = sum, Name = NameOf(id) });
			Write(zdo, hearts);
			return;
		}
		string oldName = OwnerName(zdo);
		SetOwner(zdo, id);
		string animalName = tame.GetHoverName();
		Note(id, "gcow_msg_won", animalName, oldName);
		Note(owner, "gcow_msg_lost", animalName, NameOf(id));
	}

	/// <summary>The local player has petted an animal (after the pause of Animal Care).</summary>
	internal static void Petted(Player player, Tameable tame)
	{
		ZNetView? view = tame.m_nview;
		if (!Enabled.Value || view == null || !view.IsValid())
		{
			return;
		}
		if (view.IsOwner())
		{
			PetBy(tame, player.GetPlayerID());
		}
		else
		{
			ZRoutedRpc.instance?.InvokeRoutedRPC(view.GetZDO().GetOwner(), PetRpc, view.GetZDO().m_uid);
		}
	}

	private static void RPC_Pet(long sender, ZDOID id)
	{
		Tameable? tame = Find(id);
		if (tame != null)
		{
			PetBy(tame, Care.PlayerIdOfSession(sender));
		}
	}

	/// <summary>At the network owner of the animal: the pause and the distance count here, whatever the sender claims.</summary>
	private static void PetBy(Tameable tame, long id)
	{
		ZDO? player = PlayerZdo(id);
		if (player == null || ZNet.instance == null || !tame.m_nview.IsOwner() || Vector3.Distance(player.GetPosition(), tame.transform.position) > PetRange)
		{
			return;
		}
		int key = ("gc_owner_pet_" + id.ToString(CultureInfo.InvariantCulture)).GetStableHashCode();
		ZDO zdo = tame.m_nview.GetZDO();
		long now = ZNet.instance.GetTime().Ticks;
		double passed = TimeSpan.FromTicks(now - zdo.GetLong(key, 0L)).TotalSeconds;
		if (passed >= 0.0 && passed < Care.PetCooldown.Value * 0.95) // clocks differ a little
		{
			return;
		}
		zdo.Set(key, now);
		AddCare(tame, id, PetPoints);
	}

	/// <summary>Affection of a player for this animal (0 to 100).</summary>
	internal static int Affection(ZDO zdo, long id) => Mathf.FloorToInt(Read(zdo).Where(h => h.Id == id).Select(h => h.Points).FirstOrDefault());

	/// <summary>Lines for Alt+E: the owner and everybody's affection.</summary>
	internal static string Info(ZDO zdo)
	{
		if (!Enabled.Value || OwnerOf(zdo) == 0L)
		{
			return "";
		}
		string text = "\n" + HoverLine(zdo);
		List<Heart> hearts = Read(zdo);
		if (hearts.Count > 0)
		{
			text += "\n" + GcLoc.Get("gcow_affection", string.Join(", ", hearts.OrderByDescending(h => h.Points).Select(h => h.Name + " " + Mathf.FloorToInt(h.Points) + "/" + (int)Goal)));
		}
		return text;
	}

	// ------------------------------------------------------------------ Hover and gift

	private static string HoverLine(ZDO zdo)
	{
		Player? local = Player.m_localPlayer;
		if (local != null && OwnerOf(zdo) == local.GetPlayerID())
		{
			return GcLoc.Get("gcow_hover_own");
		}
		string name = OwnerName(zdo);
		return name.Length > 0 ? GcLoc.Get("gcow_hover", name) : GcLoc.Get("gcow_hover_unknown");
	}

	internal static string Hover(Tameable tame)
	{
		Character? animal = tame.m_character;
		Player? local = Player.m_localPlayer;
		if (!Enabled.Value || local == null || animal == null || !tame.IsTamed() || Care.Summoned(animal))
		{
			return "";
		}
		ZDO zdo = tame.m_nview.GetZDO();
		if (OwnerOf(zdo) == 0L)
		{
			return "";
		}
		string text = "\n" + HoverLine(zdo);
		if (OwnerOf(zdo) == local.GetPlayerID() && zdo.GetString(SoulHash, "").Length == 0 && Receiver(local) is Player other)
		{
			text += "\n" + Localization.instance.Localize(GcLoc.Get("gcow_hover_gift", other.GetPlayerName()));
		}
		return text;
	}

	private static Player? Receiver(Player giver)
	{
		Player? best = null;
		float distance = GiftRange;
		foreach (Player player in Player.GetAllPlayers())
		{
			if (player != null && player != giver && !player.IsDead() && Vector3.Distance(player.transform.position, giver.transform.position) is float d && d <= distance)
			{
				distance = d;
				best = player;
			}
		}
		return best;
	}

	/// <summary>Alt + Shift + E on an own animal: give it to the nearest player; asks once before it does.</summary>
	internal static bool Gift(Player player, Tameable tame)
	{
		ZNetView? view = tame.m_nview;
		if (!Enabled.Value || view == null || !view.IsValid() || !tame.IsTamed() || OwnerOf(view.GetZDO()) != player.GetPlayerID())
		{
			return false;
		}
		ZDO zdo = view.GetZDO();
		string name = tame.GetHoverName();
		if (zdo.GetString(SoulHash, "").Length > 0)
		{
			player.Message(MessageHud.MessageType.Center, GcLoc.Get("gcow_gift_soul", name));
			return true;
		}
		Player? other = Receiver(player);
		if (other == null)
		{
			player.Message(MessageHud.MessageType.Center, GcLoc.Get("gcow_gift_nobody"));
			return true;
		}
		long to = other.GetPlayerID();
		if (Time.time > giftUntil || giftAnimal != zdo.m_uid || giftTo != to)
		{
			giftAnimal = zdo.m_uid;
			giftTo = to;
			giftUntil = Time.time + 5f;
			player.Message(MessageHud.MessageType.Center, GcLoc.Get("gcow_gift_ask", name, other.GetPlayerName()));
			return true;
		}
		giftUntil = 0f;
		if (Links.ForTame(tame) is Link link)
		{
			Links.Detach(link, "gcls_detached"); // your leash comes back to you
		}
		if (view.IsOwner())
		{
			Give(tame, player.GetPlayerID(), to);
		}
		else
		{
			ZRoutedRpc.instance?.InvokeRoutedRPC(zdo.GetOwner(), GiftRpc, zdo.m_uid, to);
		}
		return true;
	}

	private static void RPC_Gift(long sender, ZDOID id, long to)
	{
		Tameable? tame = Find(id);
		if (tame != null)
		{
			Give(tame, Care.PlayerIdOfSession(sender), to);
		}
	}

	private static void Give(Tameable tame, long from, long to)
	{
		ZNetView view = tame.m_nview;
		if (!Enabled.Value || from == 0L || to == 0L || !view.IsOwner() || OwnerOf(view.GetZDO()) != from || PlayerZdo(to) == null)
		{
			return;
		}
		SetOwner(view.GetZDO(), to);
		string name = tame.GetHoverName();
		Note(to, "gcow_msg_got", name, NameOf(from));
		Note(from, "gcow_msg_gave", name, NameOf(to));
	}

	// ------------------------------------------------------------------ Helpers

	private static void Note(long playerId, string key, string animal, string other)
	{
		long session = Care.SessionOfPlayer(playerId);
		if (session != 0L)
		{
			ZRoutedRpc.instance?.InvokeRoutedRPC(session, NoteRpc, key, animal, other);
		}
	}

	private static void RPC_Note(long sender, string key, string animal, string other)
	{
		if (Array.IndexOf(Notes, key) >= 0)
		{
			Player.m_localPlayer?.Message(MessageHud.MessageType.Center, GcLoc.Get(key, animal, other));
		}
	}

	private static Tameable? Find(ZDOID id)
	{
		GameObject? go = ZNetScene.instance != null ? ZNetScene.instance.FindInstance(id) : null;
		Tameable? tame = go != null ? go.GetComponent<Tameable>() : null;
		return tame != null && tame.m_nview != null && tame.m_nview.IsValid() ? tame : null;
	}

	/// <summary>ZDO of the player with this ID, null if offline or unknown here.</summary>
	private static ZDO? PlayerZdo(long id)
	{
		if (id == 0L)
		{
			return null;
		}
		foreach (Player player in Player.GetAllPlayers())
		{
			if (player != null && player.GetPlayerID() == id && player.m_nview != null && player.m_nview.IsValid())
			{
				return player.m_nview.GetZDO();
			}
		}
		if (ZNet.instance == null || ZDOMan.instance == null)
		{
			return null;
		}
		foreach (ZNet.PlayerInfo info in ZNet.instance.GetPlayerList())
		{
			ZDO? zdo = info.m_characterID.IsNone() ? null : ZDOMan.instance.GetZDO(info.m_characterID);
			if (zdo != null && zdo.GetLong(ZDOVars.s_playerID, 0L) == id)
			{
				return zdo;
			}
		}
		return null;
	}

	private static string NameOf(long id) => PlayerZdo(id)?.GetString(ZDOVars.s_playerName, "") ?? "";

	private static int GuildOf(long id) => PlayerZdo(id)?.GetInt(GuildHash, 0) ?? 0;

	/// <summary>Guild of the owner: his current one if he is around, else the one stored in the animal.</summary>
	private static int GuildOfOwner(ZDO zdo, long owner) => PlayerZdo(owner)?.GetInt(GuildHash, 0) ?? zdo.GetInt(GuildHash, 0);

	/// <summary>Online anywhere in the world: a client only knows nearby player objects, but the names of all players.</summary>
	private static bool Online(long id, ZDO animal)
	{
		if (PlayerZdo(id) != null)
		{
			return true;
		}
		string name = animal.GetString(NameHash, "");
		string user = animal.GetString(UserHash, "");
		return name.Length > 0 && user.Length > 0 && ZNet.instance != null && ZNet.instance.GetPlayerList().Any(p => p.m_name == name && p.m_userInfo.m_id.ToString() == user);
	}

	private static string UserOf(long id)
	{
		ZDO? player = PlayerZdo(id);
		if (player != null && ZNet.instance != null)
		{
			foreach (ZNet.PlayerInfo info in ZNet.instance.GetPlayerList())
			{
				if (info.m_characterID == player.m_uid)
				{
					return info.m_userInfo.m_id.ToString();
				}
			}
		}
		return "";
	}

	/// <summary>Own guild into the own player object, where other computers read it (Care.Publish, every 2 s).</summary>
	internal static void PublishGuild(ZDO player)
	{
		int guild = GcGuildInfo.OwnGuildId() + 1;
		if (player.GetInt(GuildHash, 0) != guild)
		{
			player.Set(GuildHash, guild);
		}
	}

	private static List<Heart> Read(ZDO zdo)
	{
		List<Heart> hearts = new();
		foreach (string part in zdo.GetString(HeartsHash, "").Split(';'))
		{
			string[] fields = part.Split(new[] { '=' }, 3);
			if (fields.Length == 3 && long.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long id)
				&& float.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float points))
			{
				hearts.Add(new Heart { Id = id, Points = points, Name = fields[2] });
			}
		}
		return hearts;
	}

	private static void Write(ZDO zdo, IEnumerable<Heart> hearts)
	{
		StringBuilder sb = new();
		foreach (Heart heart in hearts.Where(h => h.Points > 0f).OrderByDescending(h => h.Points).Take(MaxHearts))
		{
			sb.Append(sb.Length > 0 ? ";" : "").Append(heart.Id.ToString(CultureInfo.InvariantCulture)).Append('=')
				.Append(heart.Points.ToString("0.#", CultureInfo.InvariantCulture)).Append('=').Append(heart.Name.Replace(';', ' ').Replace('=', ' '));
		}
		zdo.Set(HeartsHash, sb.ToString());
	}
}
