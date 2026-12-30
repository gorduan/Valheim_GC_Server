using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace GC.Server.Leash;

/// <summary>
/// Animal sets (Gorduan, 30.12.2026): leash, whistle and saddle join armour and weapons as an EpicLoot set. Five pieces, four are
/// enough for the main effect. Two pieces help animal and holder a little, three set the fighting style, four the main effect.
/// </summary>
internal sealed partial class BondStats
{
	public float SetRage;    // Bjarki: holder or bear below 30 % health: holder and bears +x % damage
	public float SetHerd;    // Auðhumla: x % of every hit on holder or animal are shared by the others
	public float SetHarvest; // Hel: kills of holder or animals heal both by x %
	public float SetTrail;   // Surt: a ridden mount leaves fire behind, x fire damage per second
	public float SetThunder; // Odin: every whistle strikes enemies around the obeying animals for x lightning damage
	public float SetPack;    // Fenrir: holder and animals +x % damage per tamed wolf nearby (at most 5)
}

internal static partial class LeashMagic
{
	/// <summary>Every set, piece and set effect id starts like this; AnimalSets finds the pieces by it.</summary>
	internal const string SetPrefix = "GC_Set";

	private enum SetSlot { Leash, Whistle, Saddle, Gear }

	private sealed class SetPiece
	{
		public SetSlot Slot;
		public string Key = "";
		/// <summary>Saddle or gear: the item (first one for the test command) and its variants. Leash and whistle: from the boss.</summary>
		public string[] Prefabs = Array.Empty<string>();
		/// <summary>Fixed effects; 0–0: EpicLoot's own range for the rarity.</summary>
		public (string Type, float Min, float Max)[] Effects = Array.Empty<(string, float, float)>();
	}

	private sealed class AnimalSet
	{
		public string Key = "";
		public string Name = "";
		public string Boss = "";
		/// <summary>Only drops while this species is enabled (bears), empty: always.</summary>
		public string Species = "";
		public bool Mythic;
		public SetPiece[] Pieces = Array.Empty<SetPiece>();
		public (int Count, string Type, float Value)[] Bonuses = Array.Empty<(int, string, float)>();
		public string Id => SetPrefix + Name;
		public string PieceId(SetPiece piece) => Id + "_" + piece.Key;
		public string TextKey(SetPiece piece) => "gc_leg_set_" + Key + "_" + piece.Key.ToLowerInvariant();
	}

	private static SetPiece LeashPiece(params (string, float, float)[] effects) => new() { Slot = SetSlot.Leash, Key = "Leash", Effects = effects };

	private static SetPiece WhistlePiece(params (string, float, float)[] effects) => new() { Slot = SetSlot.Whistle, Key = "Whistle", Effects = effects };

	private static SetPiece SaddlePiece(string prefab, params (string, float, float)[] effects) => new() { Slot = SetSlot.Saddle, Key = "Saddle", Prefabs = new[] { prefab }, Effects = effects };

	private static SetPiece GearPiece(string key, string effect, params string[] prefabs) => new() { Slot = SetSlot.Gear, Key = key, Prefabs = prefabs, Effects = new[] { (effect, 0f, 0f) } };

	/// <summary>Main effects, only as set bonus (never rolled). The value here is only the default, the sets carry their own.</summary>
	private static readonly Effect[] SetSpecials =
	{
		Special("GC_SetPack", "set_pack", 5),
		Special("GC_SetRage", "set_rage", 30),
		Special("GC_SetHerd", "set_herd", 30),
		Special("GC_SetHarvest", "set_harvest", 10),
		Special("GC_SetTrail", "set_trail", 40),
		Special("GC_SetThunder", "set_thunder", 100),
	};

	private static readonly AnimalSet[] AnimalSetList =
	{
		new()
		{
			Key = "fenrir", Name = "Fenrir", Boss = "defeated_dragon",
			Pieces = new[]
			{
				LeashPiece(("GC_LeashAnimalDamage", 30f, 45f), ("GC_LeashAnimalSpeed", 30f, 50f)),
				WhistlePiece(("GC_LeashAnimalAttackSpeed", 10f, 17f), ("GC_LeashAnimalSpeed", 13f, 20f)),
				GearPiece("Hood", "IncreaseHealth", "HelmetFenring"),
				GearPiece("Pelt", "ModifyArmor", "ArmorFenringChest"),
				GearPiece("Claws", "ModifyAttackSpeed", "FistFenrirClaw"),
			},
			Bonuses = new[]
			{
				(2, "GC_LeashBondSpeed", 10f), (2, "GC_LeashAnimalSpeed", 15f),
				(3, "LifeSteal", 5f), (3, "GC_LeashLifeSteal", 5f),
				(4, "GC_SetPack", 5f),
			},
		},
		new()
		{
			Key = "bjarki", Name = "Bjarki", Boss = "defeated_dragon", Species = "Bjorn",
			Pieces = new[]
			{
				LeashPiece(("GC_LeashAnimalHealth", 30f, 45f), ("GC_LeashStaggerPower", 15f, 20f)),
				WhistlePiece(("GC_LeashAnimalHealth", 13f, 20f), ("GC_LeashBerserk", 17f, 17f)),
				SaddlePiece(Saddles.BearSaddle, ("GC_LeashAnimalDamage", 30f, 45f), ("GC_SaddleStamina", 40f, 60f)),
				GearPiece("Hood", "IncreaseHealth", "HelmetBerserkerHood"),
				GearPiece("Claws", "ModifyAttackSpeed", "FistBjornClaw"),
			},
			Bonuses = new[]
			{
				(2, "GC_LeashBondRegen", 1f), (2, "GC_LeashAnimalHealth", 15f),
				(3, "ModifyStaggerDamage", 25f), (3, "GC_LeashStaggerPower", 25f),
				(4, "GC_SetRage", 30f),
			},
		},
		new()
		{
			Key = "audhumla", Name = "Audhumla", Boss = "defeated_goblinking",
			Pieces = new[]
			{
				LeashPiece(("GC_LeashAnimalHealth", 35f, 50f), ("GC_LeashAnimalRegen", 3f, 4f)),
				WhistlePiece(("GC_LeashAnimalHealth", 13f, 20f), ("GC_LeashSteadfast", 1f, 1f)),
				SaddlePiece("SaddleLox", ("GC_LeashAnimalHealth", 30f, 50f), ("GC_SaddleStamina", 40f, 60f)),
				GearPiece("Cape", "IncreaseHealth", "CapeLox"),
				GearPiece("Atgeir", "ModifyPhysicalDamage", "AtgeirBlackmetal"),
			},
			Bonuses = new[]
			{
				(2, "GC_LeashBondCarry", 100f), (2, "GC_LeashAnimalHealth", 15f),
				(3, "ReduceStaggerTaken", 30f), (3, "GC_LeashSteadfast", 1f),
				(4, "GC_SetHerd", 30f),
			},
		},
		new()
		{
			Key = "hel", Name = "Hel", Boss = "defeated_goblinking", Species = "Bjorn",
			Pieces = new[]
			{
				LeashPiece(("GC_LeashAnimalDamage", 30f, 45f), ("GC_LeashEvade", 10f, 15f)),
				WhistlePiece(("GC_LeashSpiritBite", 8f, 8f), ("GC_LeashFearless", 1f, 1f)),
				SaddlePiece(Saddles.UnbjornSaddle, ("GC_LeashAnimalDamage", 30f, 45f), ("GC_SaddleStaminaSave", 20f, 35f)),
				GearPiece("Visage", "IncreaseHealth", "HelmetBerserkerUndead"),
				GearPiece("Claws", "ModifyAttackSpeed", "FistBjornUndeadClaw"),
			},
			Bonuses = new[]
			{
				(2, "AddPoisonResistancePercentage", 25f), (2, "GC_LeashSpiritBite", 10f),
				(3, "Executioner", 50f), (3, "GC_LeashEvade", 10f),
				(4, "GC_SetHarvest", 10f),
			},
		},
		new()
		{
			Key = "surt", Name = "Surt", Boss = "defeated_fader",
			Pieces = new[]
			{
				LeashPiece(("GC_LeashFireBite", 8f, 10f), ("GC_LeashAnimalSpeed", 50f, 70f)),
				WhistlePiece(("GC_LeashFireBite", 8f, 8f), ("GC_LeashAnimalSpeed", 17f, 27f)),
				SaddlePiece("SaddleAsksvin", ("GC_LeashAnimalSpeed", 20f, 30f), ("GC_SaddleStaminaSave", 20f, 35f)),
				GearPiece("Cloak", "IncreaseHealth", "CapeAsksvin"),
				GearPiece("Sword", "ModifyPhysicalDamage", "SwordNiedhogg", "SwordNiedhoggBlood", "SwordNiedhoggLightning", "SwordNiedhoggNature"),
			},
			Bonuses = new[]
			{
				(2, "AddFireResistancePercentage", 25f), (2, "GC_LeashAnimalResist", 15f),
				(3, "AddFireDamage", 20f), (3, "GC_LeashFireBite", 15f),
				(4, "GC_SetTrail", 40f),
			},
		},
		new()
		{
			Key = "odin", Name = "Odin", Boss = "defeated_frozenking_p3", Mythic = true,
			Pieces = new[]
			{
				LeashPiece(("GC_LeashAnimalDamage", 55f, 75f), ("GC_LeashAnimalSpeed", 70f, 90f), ("GC_LeashThunder", 12f, 12f)),
				WhistlePiece(("GC_LeashThunder", 10f, 10f), ("GC_LeashAnimalSpeed", 20f, 30f)),
				SaddlePiece(Saddles.MooseSaddle, ("GC_LeashAnimalSpeed", 30f, 40f), ("GC_SaddleStamina", 55f, 80f)),
				GearPiece("Cape", "IncreaseHealth", "CapeDeepNorth"),
				GearPiece("Spear", "ModifyPhysicalDamage", "SpearGold", "SpearGold_BloodLightning", "SpearGold_FrostFire"),
			},
			Bonuses = new[]
			{
				(2, "GC_LeashBondSpeed", 10f), (2, "GC_LeashAnimalSpeed", 15f),
				(3, "AddLightningDamage", 20f), (3, "GC_LeashThunder", 15f),
				(4, "GC_SetThunder", 100f),
			},
		},
	};

	private static string SetRequirement(AnimalSet set, SetSlot slot) => slot switch
	{
		// the lock on our own items (RequirementsLockPostfix) goes by these beginnings
		SetSlot.Leash => Requirement + "_set_" + set.Key,
		SetSlot.Whistle => WhistleUniqueRequirement + "_set_" + set.Key,
		SetSlot.Saddle => SaddleRequirement + "_set_" + set.Key,
		_ => "GC_AfterBoss_set_" + set.Key,
	};

	/// <summary>Items a piece can be rolled on: leashes and whistles from the biome of the boss upwards, otherwise its own list.</summary>
	private static string[] PiecePrefabs(AnimalSet set, SetPiece piece) => piece.Slot switch
	{
		SetSlot.Leash => Plugin.Tiers.Where(t => t.Rank >= LeashRankAfter[set.Boss]).Select(t => t.PrefabName).ToArray(),
		SetSlot.Whistle => Whistles.Tiers.Where(t => t.Level >= WhistleLevelAfter[set.Boss]).Select(t => t.PrefabName).ToArray(),
		_ => piece.Prefabs,
	};

	/// <summary>Conditions, effects, pieces and sets (from Register). Returns the number of sets.</summary>
	private static int RegisterSets(ref int effects)
	{
		foreach (Effect effect in SetSpecials)
		{
			effects += Call("AddMagicEffect", EffectJson(effect)) != null ? 1 : 0;
		}
		int sets = 0;
		foreach (AnimalSet set in AnimalSetList)
		{
			string boss = set.Boss;
			string species = set.Species;
			Func<ItemDrop.ItemData, object, string, bool, bool, bool, bool> allowed = (item, magicItem, effectType, lootRoll, augmentRoll, runeRoll)
				=> item != null && BossDefeated(boss) && (species.Length == 0 || SpeciesEnabled == null || SpeciesEnabled(species));
			foreach (SetSlot slot in set.Pieces.Select(p => p.Slot).Distinct())
			{
				Call("RegisterMagicEffectRequirement", SetRequirement(set, slot), allowed);
			}
			foreach (SetPiece piece in set.Pieces)
			{
				// whistles carry only their fixed effects, like the unique ones
				int count = piece.Slot == SetSlot.Whistle ? piece.Effects.Length : -1;
				Call("AddLegendaryItem", set.Mythic ? "Mythic" : "Legendary", SetPieceJson(set, piece, count));
			}
			sets += Call("AddLegendarySet", set.Mythic ? "Mythic" : "Legendary", SetJson(set)) != null ? 1 : 0;
		}
		Call("RegisterEquipmentProvider", "gc_animal_sets", new Func<Player, List<ItemDrop.ItemData>>(AnimalSets.Provided));
		return sets;
	}

	private static string Quoted(IEnumerable<string> names) => "[\"" + string.Join("\",\"", names) + "\"]";

	private static string SetPieceJson(AnimalSet set, SetPiece piece, int effectCount)
	{
		StringBuilder sb = new();
		sb.Append("{\"ID\":\"").Append(set.PieceId(piece)).Append("\",\"Name\":\"$").Append(set.TextKey(piece))
			.Append("\",\"Description\":\"$gc_set_").Append(set.Key).Append("_desc\",\"Requirements\":{\"AllowedItemNames\":").Append(Quoted(PiecePrefabs(set, piece)))
			.Append(",\"ExternalRequirements\":[\"").Append(SetRequirement(set, piece.Slot)).Append("\"]},\"GuaranteedMagicEffects\":[");
		for (int i = 0; i < piece.Effects.Length; i++)
		{
			(string type, float min, float max) = piece.Effects[i];
			sb.Append(i > 0 ? "," : "").Append("{\"Type\":\"").Append(type).Append('"');
			if (max > 0f)
			{
				sb.Append(",\"Values\":").Append(ValuesJson(min, max));
			}
			sb.Append('}');
		}
		sb.Append("],\"GuaranteedEffectCount\":").Append(effectCount).Append(",\"SelectionWeight\":1,\"IsSetItem\":true}");
		return sb.ToString();
	}

	private static string ValuesJson(float min, float max) => "{\"MinValue\":" + Num(min) + ",\"MaxValue\":" + Num(max) + ",\"Increment\":" + (max > min ? "1" : "0") + "}";

	private static string SetJson(AnimalSet set)
	{
		StringBuilder sb = new();
		sb.Append("{\"ID\":\"").Append(set.Id).Append("\",\"Name\":\"$gc_set_").Append(set.Key).Append("\",\"Rarities\":")
			.Append(set.Mythic ? "[\"Mythic\",\"Ancient\"]" : "[\"Legendary\",\"Mythic\",\"Ancient\"]")
			.Append(",\"LegendaryIDs\":").Append(Quoted(set.Pieces.Select(set.PieceId))).Append(",\"SetBonuses\":[");
		for (int i = 0; i < set.Bonuses.Length; i++)
		{
			(int count, string type, float value) = set.Bonuses[i];
			sb.Append(i > 0 ? "," : "").Append("{\"Count\":").Append(count).Append(",\"Effect\":{\"Type\":\"").Append(type)
				.Append("\",\"Values\":").Append(ValuesJson(value, value)).Append("}}");
		}
		sb.Append("]}");
		return sb.ToString();
	}

	/// <summary>Values of the main effects; false: none of them.</summary>
	private static bool ApplySet(BondStats s, string type, float v)
	{
		switch (type)
		{
			case "GC_SetPack": s.SetPack += v; return true;
			case "GC_SetRage": s.SetRage += v; return true;
			case "GC_SetTrail": s.SetTrail += v; return true;
			case "GC_SetThunder": s.SetThunder += v; return true;
			case "GC_SetHarvest": s.SetHarvest += v; return true;
			case "GC_SetHerd": s.SetHerd = Math.Min(75f, s.SetHerd + v); return true;
			default: return false;
		}
	}

	private static IEnumerable<string> SetLocalizationKeys()
	{
		foreach (Effect effect in SetSpecials)
		{
			yield return "gc_me_" + effect.Key;
			yield return "gc_me_" + effect.Key + "_desc";
		}
		foreach (AnimalSet set in AnimalSetList)
		{
			yield return "gc_set_" + set.Key;
			yield return "gc_set_" + set.Key + "_desc";
			foreach (SetPiece piece in set.Pieces)
			{
				yield return set.TextKey(piece);
			}
		}
	}

	/// <summary>Set pieces for the test command gc_einzigartig.</summary>
	private static IEnumerable<UniqueInfo> SetUniques()
	{
		foreach (AnimalSet set in AnimalSetList)
		{
			foreach (SetPiece piece in set.Pieces)
			{
				yield return new UniqueInfo { Id = set.PieceId(piece), Kind = set.Mythic ? "Mythic" : "Legendary", Key = set.TextKey(piece).Substring("gc_leg_".Length), Prefab = PiecePrefabs(set, piece)[0], Effects = piece.Effects };
			}
		}
	}

	private static MethodInfo? activeSetEffects;
	private static bool activeSetEffectsResolved;

	/// <summary>Bonuses of all active sets of the player as EpicLoot's JSON (own effects and EpicLoot's), empty: none.</summary>
	internal static string ActiveSetEffects(Player player)
	{
		if (!activeSetEffectsResolved)
		{
			activeSetEffectsResolved = true;
			activeSetEffects = api?.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(m => m.Name == "GetAllActiveSetMagicEffects" && m.GetParameters().Length == 2);
			if (activeSetEffects == null)
			{
				Plugin.Log.LogWarning("Tierleinen: EpicLoot.API.GetAllActiveSetMagicEffects fehlt, die Tier-Sets wirken nicht.");
			}
		}
		return activeSetEffects?.Invoke(null, new object?[] { player, null }) is List<string> list ? string.Concat(list) : "";
	}

	internal static void InvalidateEffects(Player player) => Call("InvalidatePlayerEffectCache", player);
}

/// <summary>
/// Animal sets while playing. Everything runs at the holder: the animals on active leashes and the mount belong to them.
/// EpicLoot counts the pieces; it learns of leashes (while an animal hangs on them) and whistles (in the inventory or the
/// leash bar) through an equipment provider. Saddles come from SaddleUniqueEffects while riding.
/// </summary>
internal static class AnimalSets
{
	private const float PollInterval = 0.5f;
	private const float PackRange = 20f;
	private const int PackMax = 5;
	private const float RageBelow = 0.3f;
	private const float HerdRange = 15f;
	private const float HarvestRange = 30f;
	private const float ThunderRange = 6f;
	private const float TrailSeconds = 3f;
	private const float TrailStep = 2f;
	private const float TrailWidth = 2f;
	private const float TrailMinSpeed = 3f;
	/// <summary>Hel in the player ZDO: whoever owns the victim needs to know it.</summary>
	private static readonly int HarvestHash = "gc_set_harvest".GetStableHashCode();

	private static readonly List<ItemDrop.ItemData> Pieces = new();
	private static readonly List<ItemDrop.ItemData> Found = new();
	private static readonly List<ItemDrop.ItemData> NoPieces = new();
	private static readonly List<string> Texts = new();
	private static readonly List<string> FoundTexts = new();
	private static readonly List<Character> Near = new();
	private static readonly Dictionary<Character, (BondStats Own, BondStats Set, float Damage, BondStats Sum)> Sums = new();
	/// <summary>Own animals on active leashes and the mount, this frame.</summary>
	private static readonly List<Character> Herd = new();
	private static Player? owner;
	private static string lastJson = "";
	private static float nextPoll;
	private static int wolves;

	/// <summary>Sum of the bonuses of all active sets of the own player.</summary>
	internal static BondStats Current { get; private set; } = BondStats.None;

	internal static List<ItemDrop.ItemData> Provided(Player player) => player != null && player == Player.m_localPlayer ? Pieces : NoPieces;

	/// <summary>Every frame from Bonds.Tick, after leashes and saddle: add the set bonuses to the animals and the holder.</summary>
	internal static void Tick(Player? local, Dictionary<Character, BondStats> animals, BondStats holder)
	{
		if (!LeashMagic.Available || local == null)
		{
			return;
		}
		if (owner != local)
		{
			owner = local; // new world or respawn
			Pieces.Clear();
			Texts.Clear();
			Sums.Clear();
			while (Trail.Count > 0)
			{
				RemoveFlame(); // died while riding: the flames would burn on
			}
			Burned.Clear();
			lastJson = "";
			Current = BondStats.None;
			nextPoll = 0f;
		}
		Herd.Clear();
		foreach (Link link in Links.Active)
		{
			if (link.Holder == local && link.Animal != null && !link.Traveling && !link.Animal.IsDead())
			{
				Herd.Add(link.Animal);
			}
		}
		Character? mount = Saddles.RiddenMount(local);
		if (mount != null && !Herd.Contains(mount))
		{
			Herd.Add(mount);
		}
		if (Time.time >= nextPoll)
		{
			nextPoll = Time.time + PollInterval;
			Poll(local);
		}
		UpdateTrail(local, mount);
		if (ReferenceEquals(Current, BondStats.None))
		{
			return;
		}
		float pack = Current.SetPack * wolves;
		holder.HolderCarry += Current.HolderCarry;
		holder.HolderSpeed += Current.HolderSpeed;
		holder.HolderRegen += Current.HolderRegen;
		float rage = Current.SetRage > 0f && Raging(local) ? Current.SetRage : 0f;
		holder.HolderHunt += Current.HolderHunt + pack + rage;
		foreach (Character animal in Herd)
		{
			animals[animal] = Sum(animal, animals.TryGetValue(animal, out BondStats own) ? own : BondStats.None, pack + (rage > 0f && IsBear(animal) ? rage : 0f));
		}
	}

	/// <summary>
	/// Hel (Character.OnDeath at the owner of the victim): the holder, one of their leashed animals or their mount killed an
	/// enemy, so the holder and those animals within 30 m heal by x % of their health (Heal reaches every owner).
	/// </summary>
	internal static void Harvest(Character victim)
	{
		ZNetView? view = victim.m_nview;
		if (victim.IsPlayer() || victim.IsTamed() || view == null || !view.IsValid() || !view.IsOwner())
		{
			return;
		}
		Character? killer = victim.m_lastHit?.GetAttacker();
		Player? holder = killer as Player ?? HolderOf(killer);
		if (holder == null || holder.IsDead() || holder.m_nview == null || !holder.m_nview.IsValid())
		{
			return;
		}
		float percent = Mathf.Clamp(holder.m_nview.GetZDO().GetFloat(HarvestHash, 0f), 0f, 100f);
		if (percent <= 0f)
		{
			return;
		}
		holder.Heal(holder.GetMaxHealth() * percent / 100f, true);
		List<Character> around = new(); // own list: a kill can happen while Thunder walks through Near
		Character.GetCharactersInRange(holder.transform.position, HarvestRange, around);
		foreach (Character animal in around)
		{
			if (animal != null && !animal.IsPlayer() && !animal.IsDead() && !Bonds.IsFainted(animal) && HolderOf(animal) == holder)
			{
				animal.Heal(animal.GetMaxHealth() * percent / 100f, true);
			}
		}
	}

	/// <summary>Who holds the leash of this animal or rides it (known to every client from the ZDO), otherwise null.</summary>
	private static Player? HolderOf(Character? animal)
	{
		ZNetView? view = animal != null ? animal.m_nview : null;
		if (animal == null || !animal.IsTamed() || view == null || !view.IsValid())
		{
			return null;
		}
		Player? holder = Links.HolderOf(view.GetZDO());
		if (holder != null)
		{
			return holder;
		}
		Sadle? sadle = animal.m_baseAI != null && animal.m_baseAI.m_tamable != null ? animal.m_baseAI.m_tamable.m_saddle : null;
		return sadle != null && sadle.isActiveAndEnabled && sadle.HaveValidUser() ? Player.GetPlayer(view.GetZDO().GetLong(ZDOVars.s_user, 0L)) : null;
	}

	private static readonly List<Character> Sharers = new();

	/// <summary>
	/// Auðhumla (Character.ApplyDamage, after armour and resistances): the others of the herd within 15 m take their equal
	/// part of the shared damage directly from their health (UseHealth), so nothing is shared twice. Whoever would die from
	/// it takes nothing, that part stays with the one who was hit.
	/// </summary>
	internal static void Share(Character victim, HitData hit)
	{
		Player? local = Player.m_localPlayer;
		if (local == null || local != owner || Current.SetHerd <= 0f || (victim != local && !Herd.Contains(victim)) || !Able(victim) || local.InGodMode() || local.IsTeleporting())
		{
			return;
		}
		float total = hit.GetTotalDamage();
		if (total <= 0f)
		{
			return;
		}
		Sharers.Clear();
		foreach (Character animal in Herd)
		{
			AddSharer(animal, victim);
		}
		AddSharer(local, victim);
		if (Sharers.Count == 0)
		{
			return;
		}
		float share = Current.SetHerd / 100f / Sharers.Count;
		float rate = victim.IsPlayer() ? Game.m_localDamgeTakenRate : Game.instance.GetDifficultyDamageScaleEnemy(victim.transform.position) * Game.m_playerDamageRate; // as ApplyDamage does next
		float part = total * share * rate;
		int taken = 0;
		foreach (Character other in Sharers)
		{
			if (other.GetHealth() > part + 1f)
			{
				other.UseHealth(part);
				taken++;
			}
		}
		LeashUniqueEffects.Scale(hit, 1f - share * taken);
	}

	private static void AddSharer(Character other, Character victim)
	{
		if (other != null && other != victim && Able(other) && (other.transform.position - victim.transform.position).sqrMagnitude <= HerdRange * HerdRange)
		{
			Sharers.Add(other);
		}
	}

	private static bool Able(Character character) =>
		character.m_nview != null && character.m_nview.IsValid() && character.m_nview.IsOwner() && !character.IsDead() && character.GetHealth() > 0f && !Bonds.IsFainted(character);

	private static readonly HashSet<Character> Struck = new();

	/// <summary>Odin (Whistles.Mythic, at the whistler): lightning around every leashed animal that obeys, each enemy once per whistle.</summary>
	internal static void Thunder(List<Link> obeyed)
	{
		if (Current.SetThunder <= 0f || owner == null || owner != Player.m_localPlayer)
		{
			return;
		}
		Struck.Clear();
		GameObject? flash = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab("fx_himminafl_aoe") : null;
		foreach (Link link in obeyed)
		{
			Character animal = link.Animal;
			if (animal == null || !Able(animal))
			{
				continue;
			}
			Vector3 at = animal.transform.position;
			if (flash != null)
			{
				UnityEngine.Object.Instantiate(flash, at, Quaternion.identity); // picture and sound only, ends by itself
			}
			Near.Clear();
			Character.GetCharactersInRange(at, ThunderRange, Near);
			foreach (Character other in Near)
			{
				if (!Whistles.Foe(animal, other) || !Struck.Add(other))
				{
					continue;
				}
				HitData hit = new() { m_point = other.GetCenterPoint(), m_dir = (other.transform.position - at).normalized, m_hitType = HitData.HitType.EnemyHit };
				hit.m_damage.m_lightning = Current.SetThunder;
				hit.SetAttacker(animal);
				other.Damage(hit);
			}
		}
	}

	private static readonly List<(Vector3 At, float Until, GameObject? Flame)> Trail = new();
	private static readonly Dictionary<Character, float> Burned = new();
	private static float nextBurn;

	/// <summary>
	/// Surt: every 2 m a ridden mount leaves a flame for 3 s; enemies in it take fire damage once per second. The flame is
	/// only Valheim's burning effect (everybody sees it), it sets nothing on fire.
	/// </summary>
	private static void UpdateTrail(Player local, Character? mount)
	{
		if (mount != null && Current.SetTrail > 0f && mount.IsOnGround() && !mount.IsSwimming())
		{
			Vector3 velocity = mount.GetVelocity();
			velocity.y = 0f;
			Vector3 at = mount.transform.position;
			if (velocity.magnitude >= TrailMinSpeed && (Trail.Count == 0 || (Trail[Trail.Count - 1].At - at).sqrMagnitude >= TrailStep * TrailStep))
			{
				GameObject? flame = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab("vfx_Burning") : null;
				Trail.Add((at, Time.time + TrailSeconds, flame != null ? UnityEngine.Object.Instantiate(flame, at, Quaternion.identity) : null));
			}
		}
		if (Trail.Count == 0)
		{
			return;
		}
		while (Trail.Count > 0 && Time.time >= Trail[0].Until)
		{
			RemoveFlame();
		}
		if (Trail.Count == 0)
		{
			Burned.Clear();
			return;
		}
		if (Time.time < nextBurn || Current.SetTrail <= 0f)
		{
			return;
		}
		nextBurn = Time.time + 0.2f;
		Character source = mount != null ? mount : local;
		foreach (Character other in Character.GetAllCharacters().ToArray())
		{
			if ((Burned.TryGetValue(other, out float last) && Time.time - last < 1f) || !Whistles.Foe(source, other) || !InTrail(other))
			{
				continue;
			}
			Burned[other] = Time.time;
			HitData hit = new() { m_point = other.GetCenterPoint(), m_hitType = mount != null ? HitData.HitType.EnemyHit : HitData.HitType.PlayerHit };
			hit.m_damage.m_fire = Current.SetTrail;
			hit.SetAttacker(source);
			other.Damage(hit);
		}
	}

	private static void RemoveFlame()
	{
		GameObject? flame = Trail[0].Flame;
		Trail.RemoveAt(0);
		if (flame != null && ZNetScene.instance != null)
		{
			ZNetScene.instance.Destroy(flame); // the effect has no time limit of its own
		}
	}

	private static bool InTrail(Character other)
	{
		float reach = TrailWidth + other.GetRadius();
		foreach ((Vector3 at, float _, GameObject? _) in Trail)
		{
			if ((other.transform.position - at).sqrMagnitude <= reach * reach)
			{
				return true;
			}
		}
		return false;
	}

	private static bool IsBear(Character animal) => LeashMagic.LeashSpecies(animal) == "Bjorn";

	/// <summary>Bjarki: the holder or one of the own bears is below 30 % health; without a bear nobody rages.</summary>
	private static bool Raging(Player local)
	{
		bool bear = false;
		bool low = local.GetHealthPercentage() < RageBelow;
		foreach (Character animal in Herd)
		{
			if (IsBear(animal) && !Bonds.IsFainted(animal))
			{
				bear = true;
				low |= animal.GetHealthPercentage() < RageBelow;
			}
		}
		return bear && low;
	}

	/// <summary>Leash values plus set values, built anew only when one of them changes.</summary>
	private static BondStats Sum(Character animal, BondStats own, float damage)
	{
		if (Sums.TryGetValue(animal, out var known) && ReferenceEquals(known.Own, own) && ReferenceEquals(known.Set, Current) && known.Damage == damage)
		{
			return known.Sum;
		}
		if (Sums.Count > 64)
		{
			Sums.Clear(); // animals that are gone
		}
		BondStats sum = own.With(Current);
		sum.Damage += damage;
		Sums[animal] = (own, Current, damage, sum);
		return sum;
	}

	private static void Poll(Player local)
	{
		Found.Clear();
		FoundTexts.Clear();
		foreach (Link link in Links.Active)
		{
			if (link.Holder == local && link.Animal != null)
			{
				Find(link.Item);
			}
		}
		foreach (ItemDrop.ItemData item in local.GetInventory().GetAllItems())
		{
			if (Whistles.IsWhistle(item, out _))
			{
				Find(item);
			}
		}
		foreach (ItemDrop.ItemData item in LeashBar.OpenItems(local))
		{
			if (Whistles.IsWhistle(item, out _))
			{
				Find(item);
			}
		}
		if (!Found.SequenceEqual(Pieces) || !FoundTexts.SequenceEqual(Texts))
		{
			Pieces.Clear();
			Pieces.AddRange(Found);
			Texts.Clear();
			Texts.AddRange(FoundTexts);
			LeashMagic.InvalidateEffects(local);
		}
		string json = LeashMagic.ActiveSetEffects(local);
		if (json != lastJson)
		{
			lastJson = json;
			Current = json.Contains("\"GC_") ? LeashMagic.ReadJson(json) : BondStats.None;
		}
		ZNetView view = local.m_nview;
		if (view != null && view.IsValid() && view.IsOwner() && view.GetZDO().GetFloat(HarvestHash, 0f) != Current.SetHarvest)
		{
			view.GetZDO().Set(HarvestHash, Current.SetHarvest);
		}
		wolves = 0;
		if (Current.SetPack > 0f)
		{
			Near.Clear();
			Character.GetCharactersInRange(local.transform.position, PackRange, Near);
			wolves = Mathf.Min(PackMax, Near.Count(c => c != null && c.IsTamed() && !c.IsDead() && LeashMagic.LeashSpecies(c) == "Wolf"));
		}
	}

	private static void Find(ItemDrop.ItemData? item)
	{
		string? json = item != null ? LeashMagic.JsonOf(item) : null;
		if (json != null && json.Contains("\"" + LeashMagic.SetPrefix))
		{
			Found.Add(item!);
			FoundTexts.Add(json);
		}
	}
}

/// <summary>Auðhumla: share a hit within the herd (at the owner of the one who was hit, before Fate looks at it).</summary>
[HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
internal static class SetHerdPatch
{
	[HarmonyPriority(Priority.Low)]
	private static void Prefix(Character __instance, HitData hit, bool __runOriginal)
	{
		if (__runOriginal && hit != null)
		{
			AnimalSets.Share(__instance, hit);
		}
	}
}

/// <summary>Hel: a kill of the holder or one of their animals heals them (at the owner of the victim).</summary>
[HarmonyPatch(typeof(Character), nameof(Character.OnDeath))]
internal static class SetHarvestPatch
{
	private static void Prefix(Character __instance) => AnimalSets.Harvest(__instance);
}
