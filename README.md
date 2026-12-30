# GC Server (Valheim mod)

Leashes, whistles, saddles and feeding troughs for tamed animals. More tameable species, soul stones, wardrobe, supply slots, fields, ladders, large palisades, Valkyrie cart transport. Works with EpicLoot. All game languages. MIT license.

Version 1.13.0 · Author: Gorduan · License: MIT

## Features

| Feature | What it does | Install on |
|---|---|---|
| **GC core** (GC_Kern) | GC Option menu (pause and main menu) with the settings of all installed mods. Switches mods on or off, compares your mods with the server when you join. Optional: enemies get stronger with every boss you defeat. | server and all clients |
| **Outfit** (GC_Outfit) | Put gear into the wardrobe to wear its look. Stats stay those of the gear you wear. Armor pieces can be hidden. | server and all clients |
| **Portal names** (GC_Portalnamen) | Pick a portal name from a list when renaming. The server can offer its own list. | client, optional server part |
| **Supply bar** (GC_Vorratsleiste) | Extra slots below the inventory only for food, potions, meads and ammo. One click fills them from chests nearby. | server and all clients |
| **Fields for the cultivator** (GC_Felder) | Mark a field with the cultivator and it is planted for you. | client, optional server part |
| **Large palisades** (GC_Palisaden) | Large corewood stakewall and gate, twice as high and wide as the normal ones and four times as sturdy. | server and all clients |
| **Lightning coils** (GC_Blitzspule) | Lightning coils next to the Obliterator return 25, 50 or 75 % of the crafting materials (one, two or three coils). | server and all clients |
| **Feeding order** (GC_Futterfolge) | Tamed animals find food from twice as far. The highest level eats first, pregnant animals last. | server and all clients |
| **Ladder** (GC_Leiter) | Ladder pieces of 1 m that stack to any height. E takes you to the top or bottom. | server and all clients |
| **Parry** (GC_Parade) | A perfect parry throws arrows, bolts and rocks back. | server and all clients |
| **Pickaxe as weapon** (GC_Spitzhacke) | Pickaxes get a mace strike on the middle mouse button. | server and all clients |
| **Breeding limit** (GC_Zuchtgrenze) | More animals per area before breeding stops. Leashed animals count half. | server and all clients |
| **Soul stone** (GC_Seelenstein) | Stores one tamed animal and summons it where you look. Works through portals. If the animal dies, it returns to the stone and has to rest. If the stone is destroyed, the animal dies. | server and all clients |
| **Animal species and saddles** (GC_Tierarten) | Tame bears, deer, hares, seals and Necks. Animals reach higher levels, can be born with stars and drop more. Adds bear cubs, saddles for bears and Viles, and young animals that fight. Summoned skeletons train on training dummies. Needs GC_Tiere. | server and all clients |
| **Animals: leashes, whistles, animal care, feeding troughs** (GC_Tiere) | Seven leashes, from deer hide to moose hide: animals follow you, get stronger, attack on command and can be tied to posts. Taking animals through a portal costs coins, more for rarer animals and for stars. Every tamed animal has an owner and can be won over by feeding and petting. Four whistles command all your animals nearby. Also the Animal Care skill, animal levels, and feeding troughs that refill from chests nearby. | server and all clients |
| **Valkyrie transport** (GC_WalkuerenTransport) | Blow the whistle and a valkyrie carries your cart for 20 lox meat. Expect a raid when it lands. Needs GC_Tiere. | server and all clients |

## Compatibility

All optional unless the table says otherwise.

- **[EpicLoot](https://thunderstore.io/c/valheim/p/RandyKnapp/EpicLoot/)**
  - GC_Kern: Optional boss progression counts EpicLoot as at least +10 %.
  - GC_Blitzspule: Enchanted items also return 50-80 % of their sacrifice products.
  - GC_Parade: Deflecting also works with EpicLoot's parry window effect.
  - GC_Tiere: Leashes, whistles and all saddles (also those of GC_Tierarten) can be enchanted with their own effects, including unique legendary and mythic items. Six animal sets join them with armor and weapons.
  - GC_WalkuerenTransport: Carried items keep their enchantments.
- **[ValheimPlus](https://thunderstore.io/c/valheim/p/Grantapher/ValheimPlus_Grantapher_Temporary/)**
  - GC_Kern: Shows the ValheimPlus settings in the GC Option menu; change them in the main menu.
  - GC_Blitzspule: Coils still need an Obliterator, even if ValheimPlus allows free placement.
- **[World Advancement Progression](https://thunderstore.io/c/valheim/p/VentureValheim/World_Advancement_Progression/)**
  - GC_Kern: Boss progression counts the bosses each player has defeated (private keys).
  - GC_Tiere: Legendary and mythic leashes and whistles check the bosses each player has defeated.
- **[PlantEverything](https://thunderstore.io/c/valheim/p/Advize/PlantEverything/)**
  - GC_Kern: Its texts come back after changing the language in game.
  - GC_Felder: Fields use their own spacing for its berry bushes and other plants without growth rules.
- **[PlantEasily](https://thunderstore.io/c/valheim/p/Advize/PlantEasily/)**
  - GC_Felder: Fields stop planting automatically while PlantEasily is installed (it plants whole grids itself).
- **[Mod Menu](https://thunderstore.io/c/valheim/p/Dismonder/ModMenu/)**
  - GC_Kern: The GC Option menu replaces it: switch any mod on or off, with profiles and dependencies. Its list and profiles are taken over once.
- **All other mods**
  - GC_Kern: The GC Option menu shows and edits the settings of every installed mod, server rules (Jotunn, ServerSync) only for admins. On joining, the mod check lists every mod that differs from the server.

## Setup

- Every feature can be switched off and adjusted on its own in the GC Option menu or in `BepInEx/config/gorduan.gc.<id>.cfg`. The server sets the server rules.
- Features marked "server and all clients" must be installed and switched on in the same way everywhere, otherwise the server refuses the connection.
- Needs [DeepTip](https://thunderstore.io/c/valheim/p/Gorduan/DeepTip/), which explains every feature in the game.
- Keep `GC_Kern.dll`. Every GC package contains it; BepInEx loads it once and reports the others as "duplicate".
- Available in all 35 languages of Valheim.

## Credits

The sound files in `Mods/WalkuerenTransport/Assets/Sounds` are not covered by the MIT license of the code. Sources, licenses and all edits are listed in `QUELLEN.md` there (German).

**Music by Kevin MacLeod:** "Strength of the Titans", "Five Armies", "Arcadia". Kevin MacLeod (incompetech.com), licensed under Creative Commons: By Attribution 4.0, http://creativecommons.org/licenses/by/4.0/. Changes: "Five Armies" shortened, "Arcadia" used as an excerpt one octave lower with reverb (choir_doom.ogg), all normalized.

**Ride of the Valkyries:** "Ride of the Valkyries" (Richard Wagner), conducted by Philip Milman (https://pmmusic.pro/), published by Lud and Schlatts Musical Emporium, https://www.youtube.com/watch?v=uNkRW_9pHRQ. License: CC BY 3.0, https://creativecommons.org/licenses/by/3.0/. Changes: compressed, made louder, normalized, faded out.

**Screaming Hawk:** "Screaming Hawk" by PsychoBird, https://soundbible.com/1517-Screaming-Hawk.html. License: CC BY 3.0, https://creativecommons.org/licenses/by/3.0/. Changes: pitched down, doubled, reverb added (valk_screech.ogg).

**Thanks (CC0, no attribution required):** nick121087 (scream, via Wikimedia Commons), Thimras, Joth and bart (OpenGameArt). `quake_rumble.ogg` is our own synthesis.

## Inspiration & thanks

Mods and games that inspired these features or that they build on.

- **GC_Kern**
  - [Mod Menu](https://thunderstore.io/c/valheim/p/Dismonder/ModMenu/) by Dismonder: Our Mods tab takes over all of its features and imports its lists – thank you for the idea!
  - [Jötunn](https://thunderstore.io/c/valheim/p/ValheimModding/Jotunn/) by ValheimModding: Its window after a failed join was the starting point for our mod check – thank you!
  - [World Advancement Progression](https://thunderstore.io/c/valheim/p/VentureValheim/World_Advancement_Progression/) by VentureValheim: Boss progression counts each player's own boss kills through its private keys – thank you!
  - [EpicLoot](https://thunderstore.io/c/valheim/p/RandyKnapp/EpicLoot/) by RandyKnapp: Boss progression takes its extra power into account – thanks for the great loot system!
  - [ValheimPlus](https://thunderstore.io/c/valheim/p/Grantapher/ValheimPlus_Grantapher_Temporary/) by Grantapher (continuing the original by the Valheim Plus team): The GC Option menu shows its settings – thank you!
  - [PlantEverything](https://thunderstore.io/c/valheim/p/Advize/PlantEverything/) by Advize: We keep its texts after a language change in game – thanks for the great mod!
  - [ServerSync](https://github.com/blaxxun-boop/ServerSync) by blaxxun-boop: The GC Option menu lets admins edit the server rules it syncs – thank you!
- **GC_Outfit**
  - [Armoire](https://thunderstore.io/c/valheim/p/Advize/Armoire/) by Advize: We looked at its transmog before building our own wardrobe – thank you!
  - [EpicLoot](https://thunderstore.io/c/valheim/p/RandyKnapp/EpicLoot/) by RandyKnapp: The draggable wardrobe panel follows its shard slot panel – thank you for the idea!
- **GC_Vorratsleiste**
  - [EpicLoot](https://thunderstore.io/c/valheim/p/RandyKnapp/EpicLoot/) by RandyKnapp: The fill and store buttons follow its enchanting table stash – thank you for the idea!
  - [ValheimPlus](https://thunderstore.io/c/valheim/p/Grantapher/ValheimPlus_Grantapher_Temporary/) by Grantapher (continuing the original by the Valheim Plus team): Fill and store use its chests in range – thanks for the great base!
- **GC_Felder**
  - [PlantEverything](https://thunderstore.io/c/valheim/p/Advize/PlantEverything/) by Advize: We studied it first, and fields read the growth rules it changes – thank you!
  - [PlantEasily](https://thunderstore.io/c/valheim/p/Advize/PlantEasily/) by Advize: Its grid planting was our model for spacing and costs – thank you!
  - [EarthWright](https://thunderstore.io/c/valheim/p/MilkyTeam/EarthWright/) by MilkyTeam: We studied its seed grid first, and fields work alongside it – thank you!
  - [ValheimPlus](https://thunderstore.io/c/valheim/p/Grantapher/ValheimPlus_Grantapher_Temporary/) by Grantapher (continuing the original by the Valheim Plus team): We checked its planting options first, and fields work alongside it – thank you!
- **GC_Palisaden**
  - [MissingPieces](https://thunderstore.io/c/valheim/p/BentoG/MissingPieces/) by BentoG: We checked it for big palisades first – thank you!
  - [MoreGatesExtended](https://thunderstore.io/c/valheim/p/shudnal/MoreGatesExtended/) by shudnal: We checked it for big gates first – thank you!
- **GC_Blitzspule**
  - [EpicLoot](https://thunderstore.io/c/valheim/p/RandyKnapp/EpicLoot/) by RandyKnapp: Enchanted items also return part of their sacrifice products – thanks for the great loot system!
  - [ValheimPlus](https://thunderstore.io/c/valheim/p/Grantapher/ValheimPlus_Grantapher_Temporary/) by Grantapher (continuing the original by the Valheim Plus team): Works together with its free building placement – thank you!
- **GC_Futterfolge**
  - [TameCraft](https://thunderstore.io/c/valheim/p/momos3939/TameCraft/) by momos3939: We looked at its breeding features before building our own – thank you!
  - [Hearthline](https://thunderstore.io/c/valheim/p/Blackhearthx/Hearthline/) by Blackhearthx: We looked at its mate search before building our own – thank you!
  - [PenPosts](https://thunderstore.io/c/valheim/p/Einherjer/PenPosts/) by Einherjer: We looked at its feeding rules before building our own – thank you!
  - [CreatureGenetics](https://thunderstore.io/c/valheim/p/Meldurson/CreatureGenetics/) by Meldurson: We looked at its genetics before building our own – thank you!
  - [ValheimPlus](https://thunderstore.io/c/valheim/p/Grantapher/ValheimPlus_Grantapher_Temporary/) by Grantapher (continuing the original by the Valheim Plus team): We checked its breeding and taming settings first – thank you!
- **GC_Leiter**
  - [ValheimRAFT](https://thunderstore.io/c/valheim/p/zolantris/ValheimRAFT/) by zolantris: We looked at its rope ladder before building our ladder – thank you!
- **GC_Parade**
  - [PPR – Perfect Parry & Reflect](https://thunderstore.io/c/valheim/p/LJS/PPR/) by LJS: We looked at its reflect before building our own – thank you!
  - [CaptainValheim](https://thunderstore.io/c/valheim/p/sighsorry/CaptainValheim/) by sighsorry: We looked at its shield reflect before building our own – thank you!
  - [EpicLoot](https://thunderstore.io/c/valheim/p/RandyKnapp/EpicLoot/) by RandyKnapp: Deflecting also works with its parry window effect – thank you!
- **GC_Spitzhacke**
  - [MaxAxe](https://thunderstore.io/c/valheim/p/Neobotics/MaxAxe/) by Neobotics: We looked at its extra pickaxe attacks before building ours – thank you!
- **GC_Seelenstein**
  - [Poké Ball (Pokémon)](https://www.pokemon.com/) by The Pokémon Company: The soul stone works like a Poké Ball – thanks for the idea!
  - [PortablePals](https://thunderstore.io/c/valheim/p/Meldurson/PortablePals/) by Meldurson: We looked at its Pal Stone before building our own – thank you!
  - [Valheimon](https://thunderstore.io/c/valheim/p/Pfhoenix/Valheimon/) by Pfhoenix: We looked at its creature capture before building our own – thank you!
  - [CustomCreatureCarry](https://thunderstore.io/c/valheim/p/Eradorn/CustomCreatureCarry/) by Eradorn: We looked at its creature carrying before building our own – thank you!
  - [LeashMe](https://thunderstore.io/c/valheim/p/evabs/LeashMe/) by evabs: We looked at it before building our own – thank you!
  - [TeleportEverything](https://thunderstore.io/c/valheim/p/OdinPlus/TeleportEverything/) by OdinPlus: We looked at how it takes tames through portals before building our own – thank you!
  - [EpicLoot](https://thunderstore.io/c/valheim/p/RandyKnapp/EpicLoot/) by RandyKnapp: Soul stones can be enchanted with it – thank you!
- **GC_Tiere**
  - [Minecraft leads](https://minecraft.wiki/w/Lead) by Mojang Studios: Our leashes, post knots and the 12 m break are inspired by Minecraft's leads – thank you!
  - [EpicLoot](https://thunderstore.io/c/valheim/p/RandyKnapp/EpicLoot/) by RandyKnapp: Leashes, whistles and saddles use its enchanting, and many leash effects and the draggable leash bar follow its example – thank you!
  - [World Advancement Progression](https://thunderstore.io/c/valheim/p/VentureValheim/World_Advancement_Progression/) by VentureValheim: Legendary leashes and whistles check each player's own boss kills through it – thank you!
  - [LeashMe](https://thunderstore.io/c/valheim/p/evabs/LeashMe/) by evabs: We looked at its leash before building our own – thank you!
  - [PackBeasts](https://thunderstore.io/c/valheim/p/Einherjer/PackBeasts/) by Einherjer: We looked at its leash and tying before building our own – thank you!
  - [WolfPack](https://thunderstore.io/c/valheim/p/Neobotics/WolfPack/) by Neobotics: We looked at its attack command before building our own – thank you!
  - [TameMate](https://thunderstore.io/c/valheim/p/MitsurugiCM/TameMate/) by MitsurugiCM: We looked at its move and attack commands before building ours – thank you!
  - [Wolf Commands](https://thunderstore.io/c/valheim/p/Fai/Wolf_Commands/) by Fai: We looked at its commands before building ours – thank you!
  - [BetterTames](https://thunderstore.io/c/valheim/p/xtavim/BetterTames/) by xtavim: We looked at its follow and stay controls before building ours – thank you!
  - [VikingDex](https://thunderstore.io/c/valheim/p/FF15Vikings/VikingDex/) by FF15Vikings: We looked at its orders before building ours – thank you!
  - [Valheim Mastery](https://thunderstore.io/c/valheim/p/ValheimMastery/Valheim_Mastery/) by ValheimMastery: We looked at its Beastmaster skill before building Animal Care – thank you!
  - [GrindstoneSkills](https://thunderstore.io/c/valheim/p/MilkyTeam/GrindstoneSkills/) by MilkyTeam: We looked at its Husbandry skill before building Animal Care – thank you!
  - [TameCraft](https://thunderstore.io/c/valheim/p/momos3939/TameCraft/) by momos3939: We looked at its affection and taming before building Animal Care – thank you!
  - [Ranching](https://thunderstore.io/c/valheim/p/Smoothbrain/Ranching/) by Smoothbrain: We looked at its taming skill before building Animal Care – thank you!
- **GC_WalkuerenTransport**
  - [EpicLoot](https://thunderstore.io/c/valheim/p/RandyKnapp/EpicLoot/) by RandyKnapp: Carried items keep their enchantments – thank you!

Every GC package is built on [BepInExPack Valheim](https://thunderstore.io/c/valheim/p/denikson/BepInExPack_Valheim/) by denikson, [Jötunn](https://thunderstore.io/c/valheim/p/ValheimModding/Jotunn/) by ValheimModding, [HarmonyX](https://github.com/BepInEx/HarmonyX) by BepInEx.

## Requirements

- Valheim 1.0.32 with BepInExPack Valheim 5.4.2350 or newer
- Jötunn 2.30.3
- Optional: Epic Loot, ValheimPlus (some mods do more when installed)

## Building

1. Install the .NET SDK 9 or newer.
2. Copy `GamePaths.user.props.example` to `GamePaths.user.props` and set `GamePath` (your Valheim folder with BepInEx) and `JotunnDll`.
3. Run `powershell -ExecutionPolicy Bypass -File build.ps1`. The package folder and a zip for r2modman ("Import local mod") end up in `build-output/`.

`Kern/` is the GC core shared by all GC packages (the GC Option menu, settings, texts, permissions). `Patcher/` holds the preloader that lets GC Option switch mods off, `Mods/` one folder per mod, `Pakete/` the project that merges the mods into one DLL (ILRepack). Code comments and `SDK.md` are in German.

## GC packages

- [Valheim_GC_Server](https://github.com/gorduan/Valheim_GC_Server) (this repository)
- [Valheim_GC_Client](https://github.com/gorduan/Valheim_GC_Client)
- [Valheim_GC_ValheimPlusPlus](https://github.com/gorduan/Valheim_GC_ValheimPlusPlus)

## License

MIT for the code, see [LICENSE](LICENSE).

The sound files in `Mods/WalkuerenTransport/Assets/Sounds` keep their own licenses (CC0, public domain, CC BY 3.0 and 4.0), see Credits above and `QUELLEN.md` in that folder.
