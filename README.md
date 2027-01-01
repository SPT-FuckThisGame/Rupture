![Rupture](logo.png)

Rupture is a gore and ragdoll mod for **SPT 5.0**. Limbs come off where they were shot, wounds stay where the bullet went in, blood behaves like blood, and bodies fall and settle in their own physics simulation. It works in single player and, optionally, in co-op with **Fika**.

Current version: **2.0.1**, for SPT 5.0.1 (EFT 1.3.5.1.48982) on 64-bit Windows. SPT 4.1 needs Rupture 1.x.

> [!NOTE]
> Rupture was written with OpenAI Codex under human direction, review and testing. The SPT 5.0 version is a new port: it has been played in single player and by a Fika host playing alone, but not yet with other players or a headless client.

## What it does

- **Dismemberment**: Bullets and explosions sever arms and legs, through the character's own skin and clothing. Cut faces show bone, muscle and torn skin.
- **Head wounds**: Headshots leave an entry hole, a wound channel and an exit wound, up to 4 per corpse. Helmets and other headgear can fly off.
- **Bots that survive losing a leg**: Scavs and AI PMCs can lose a leg and live. They stay prone, crawl, shoot and heal, and bleed out unless they complete surgery. Players and player scavs never lose a leg this way.
- **Blood on the ground and walls**: Drops, growing pools, runs on walls, footprints, smears under dragged bodies, and spray behind and in front of a hit. Blood dries from red to brown, and rain washes it away.
- **Wounds on bodies and gear**: Bullet holes, dents in armor, torn fabric, and blood that soaks into clothing. They stay on severed limbs too.
- **Bleeding and fractures**: Light bleeds drip and heavy bleeds pulse. Broken limbs can show bone. Treatment stops the bleeding and hides the fracture; stains remain.
- **Ragdolls**: Joints bend only as far as human joints do. A dying body holds itself up for a moment and then buckles. Corpses and dropped weapons react to later bullets and explosions.
- **Shell casings**: Spent casings stay on the ground for the raid, up to a limit, and scatter when a bullet lands next to them.

## Installation

1. Close the game.
2. Download the Rupture 2.x ZIP for SPT 5.0.
3. Extract it into your SPT folder, the one that contains `EscapeFromTarkov.exe`.
4. Check that `Rupture.dll` is at `BepInEx/plugins/rupture/Rupture.dll`.
5. Start the game.

To update, extract the new ZIP over the old one. Your settings are kept. There is no server mod to install.

## Playing with Fika

Install the **same Rupture version on every client and on the host or headless client**. Rupture 2.0.1 is built against Fika 3.0.0 and Fika Headless 2.0.0. **Raids with other players or a headless client have not been tested yet.**

Rupture detects Fika by itself, and `Rupture.Fika.dll` can stay installed when you play alone.

Nobody is disconnected over a missing or different Rupture version, but they see less:

| Who has a matching Rupture | What happens |
|---|---|
| Everyone | Injuries, corpses and dropped weapons are synchronized. |
| The host, but not one of the clients | That client plays normally without Rupture's synchronized effects. |
| A client, but not the host | That client sees its own corpses, wounds and blood. Bots don't lose legs and headgear doesn't fly off. |

Blood, stains, wound shapes and the motion of severed limbs are calculated on each machine, so they can look different for each player.

**Whose settings count:** the host's settings apply to everyone for gameplay, dismemberment and ragdolls. A headless client uses the settings of the player who started the raid, unless you turn on **Force Headless Configuration** on it. Your saved settings are not changed. The tables below mark settings that stay your own with "local".

## Settings

Press `F12` in the game and open Rupture. Most settings appear only with **Advanced settings** ticked. You can also edit `BepInEx/config/com.rootdarkarchon.rupture.cfg` while the game is closed. The defaults are a good starting point.

### Dismemberment

| Setting | Default | What it does |
|---|---|---|
| **Dismemberment Enabled** | On | Turns severed limbs on or off. |
| **Limb Dismemberment Momentum Threshold (N s)** | 12 | How much bullet momentum a limb takes before it is certain to come off. Lower means more dismemberment. |
| **Automatic Headgear Detachment** | On | Lets headgear fly off after head hits. Turn it off to keep it on the corpse. |
| **Living Bot Leg Severing** | On | Lets living bots lose legs. Bullets need a leg that is already at 0 HP; explosions don't. |
| **Living Leg Severing Momentum Threshold (N s)** | 24 | The same threshold for the legs of living bots. |
| **Living Leg Severing From Explosions Only** | Off | Stops bullets from severing the legs of living bots. |
| **Living Leg Severing For Bosses And Special AI** | Off | Includes bosses, followers, raiders, rogues and cultists. |

The [living leg severing guide](docs/Living-Bot-Leg-Severing.md) explains the rules in detail.

### Blood

| Setting | Default | What it does |
|---|---|---|
| **Blood Effects Enabled** | On | Turns all of Rupture's blood on or off, including soaked clothing, body wounds and visible fractures. |
| **Blood Stream Pressure** | 0.5 | How hard blood shoots out. 1 is the stronger pressure of version 1.6.0 and earlier. Local. |
| **Killshot Stream Duration (Seconds)** | 6 | How long a fatal wound keeps bleeding. |
| **Dismemberment Stream Duration (Seconds)** | 10 | How long a stump keeps bleeding after death. |
| **Exit Wound Spatter Enabled** | On | Throws blood behind a body when the bullet exits. Local. |
| **Entry Back Spatter Enabled** | On | Throws a small spray back toward the shooter. Needs **Procedural Environment Blood**. Local. |
| **Procedural Environment Blood** | On | Draws floor and wall blood with Rupture's shader instead of the game's decals. Local. |
| **Procedural Blood Drying Time (Seconds)** | 300 | How long a thin film of blood takes to dry. Local. |
| **Procedural Body Wounds** | On | Draws wounds on bodies and gear with Rupture's shader. Your own body in first person keeps the game's version. Local. |

### Ragdolls

| Setting | Default | What it does |
|---|---|---|
| **Death Reaction Presets** | New behavior | Switches between the current death reactions and the old, more exaggerated ones. |
| **Dying Phase** | On | Lets a dying body hold itself up for a moment instead of going limp at once. |
| **Dying Hold Strength** | 1 | How firmly it holds. Above about 1.5, more corpses end up kneeling. |
| **Dying Hold Duration (s)** | 0.6 | How long it holds. |
| **Bullet Momentum Multiplier** | 1 | How hard bullets push bodies. |
| **Grenade Blast Multiplier** | 1 | How hard explosions push corpses. |
| **Wake Corpses On Impact** | On | Lets settled corpses move again when hit. |
| **Ragdoll Sleep Time** | 5 | The longest time in seconds that a corpse keeps moving. |

The **Ragdolls &#124; Joint Tone** section adjusts how stiff the joints of a corpse are.

### Multiplayer and logging

| Setting | Default | What it does |
|---|---|---|
| **Enable Corpse Prediction** | On | Fika clients: corpses react to your hits at once instead of about 0.15-0.2 s later. Local. |
| **Force Headless Configuration** | Off | Makes a headless client use its own settings. Local; applies from the next raid. |
| **Enable Debug Logging** | Off | Writes detailed logs for bug reports. Local. |

## If performance is a problem

Many severed limbs, heavy clothing and big piles of casings cost the most. Try these in order. Except for **Ragdoll Sleep Time**, they are local in Fika.

1. Lower **Maximum Retained Casings** (4096), or turn off **Persistent Casing Physics**.
2. Set **PhysX Solver** to `PGS`. It needs less processor time than the default `TGS`, but joints are held together less tightly. It applies from the next raid.
3. Lower **Ragdoll Sleep Time**.
4. If you are short on video memory, set **Maximum Body Decal Resolution** to 256. It limits the wound textures the game still uses, and applies from the next raid.
5. Lower **Procedural Environment Blood Capacity** (32768 stains). The oldest stains disappear first. It applies from the next raid.

**Maximum Ground Decals** (2048) sets how many bullet marks the game keeps, up to 2730.

## Known limitations

- Rupture skips a wound or a cut on models it can't handle. The limb then stays intact.
- A player who joins a Fika raid late doesn't see most earlier injuries. Bots that lost a leg are the exception.
- On Fika clients, corpses move about 50-250 ms behind the host.
- Other gore, ragdoll or corpse mods can conflict with Rupture. Unlike the SPT 4.1 version, this one has no special support for HollywoodFX.
- BodyDragging needs its own adapter to drag Rupture's corpses.

## Reporting a problem

1. Turn on **Enable Debug Logging** and make the problem happen again.
2. Copy `BepInEx/LogOutput.log` before you start the game again, because each start overwrites it. With Fika, copy it from the host or headless client and from every affected client.
3. Open an issue on [Rupture's GitHub page](https://github.com/SPT-FuckThisGame/Rupture/issues) with the logs, your mod list, the map and the approximate time.

If headgear is missing or can't be picked up, also say who was killed and whether it was on the corpse or on the ground.

If the log says `Rupture initialization stopped`, Rupture turned itself off. The same line gives the reason.

## For developers

- [Development setup](docs/DEVELOPMENT.md): building, testing and packaging
- [Architecture guide](docs/ARCHITECTURE.md): how the parts fit together
- [Physics ownership contract](docs/RPT-External-PhysX-Architecture.md): how Rupture's simulation and the game share corpses
- [Corpse control API](docs/CORPSE-CONTROL-API.md): moving Rupture's corpses from another mod
- [Performance measurements](docs/PERFORMANCE.md): past measurements and their limits

## License

Rupture's own source, documentation and assets are licensed under [MIT](LICENSE). Third-party parts keep their own licenses, which are included in the ZIP.
