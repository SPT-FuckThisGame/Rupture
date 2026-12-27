![Rupture](logo.png)

Rupture adds procedural gore, injury effects and reactive corpse physics to **SPT 4.1**, with optional **Fika** support.

Current version: **1.8.0**.

> [!NOTE]
> Rupture was written with OpenAI Codex under human direction, review and testing. Live-game validation remains necessary; automated checks do not establish compatibility with every setup.

## Features

- **Dismemberment and head wounds:** Bullets and explosions can sever limbs through the character's actual skin and clothing. Lethal and postmortem headshots can create entrance wounds, wound channels and exit damage, with optional headgear detachment.
- **Living bot leg severing:** Eligible bots can lose legs and remain prone, able to crawl, fight and heal. Human players and player scavs are protected. Untreated stumps cause severe health loss; completed surgery stops it but leaves the missing limb and a permanent one-HP maximum on that leg.
- **Blood and visible fractures:** Light wounds drip, heavy wounds pulse, and blood soaks clothing. Broken limbs can show exposed bone. Treatment stops further blood supply while stains remain; treated fractures lose their visuals.
- **Exit wound spatter:** Bullets that pass through a living body or corpse splatter blood on nearby surfaces behind it, in directions taken from the actual exit. This replaces the game's single back-spatter mark.
- **Reactive bodies and weapons:** Corpses and dropped weapons respond to bullets, explosions and the environment, then settle. Settled corpses can wake when hit again.
- **Persistent casings:** Graphical clients retain spent casings with local collision, scatter and sound. Casings stay until capacity eviction or raid end.

## Installation

1. Download the release ZIP for your SPT version.
2. Extract it into your SPT installation folder.
3. Check that `Rupture.dll` and its accompanying files are directly inside `BepInEx/plugins/rupture/`. Rupture keeps its PhysX mesh cache in `BepInEx/cache/Rupture/`; on first start it moves the cache older versions kept in `BepInEx/plugins/rupture/cache/` there.
4. Launch the game.

For **Fika**, install the **same Rupture release on every client and the host or headless instance** for synchronized visuals. Mixed installs still work: a client without Rupture, or with another release, joins and plays normally but does not see Rupture's synchronized effects. A Rupture client whose host or headless instance lacks a compatible Rupture runs Rupture locally, with its own corpses, wounds and blood and nothing synchronized: no living bot leg severing, headgear throws or other shared changes. Integration activates automatically. The included `Rupture.Fika.dll` can remain installed when playing solo; Fika is optional.

The current build baseline is **SPT 4.1.6 / EFT 0.16.9.40743** on Windows x64, with **Fika Core 2.4.6**. SPT 4.0 is no longer supported. Newer SPT/Fika versions are allowed to load, but changed APIs may require an updated Rupture release. Live raid acceptance, including mixed Fika installs, remains pending.

## Settings

Use the BepInEx configuration menu or edit `BepInEx/config/com.rootdarkarchon.rupture.cfg`. Many options appear under advanced settings. Start with the defaults; extreme values can cause visual or performance problems.

- **Blood Effects Enabled** also controls clothing soaking and living fracture visuals.
- **Blood Stream Pressure** (default 0.5, range 0.25–2) scales how hard every blood stream shoots out: heartbeat spurts from heavy bleeds and kill wounds, severed stumps on the living and the dead, and post-mortem flows. 1 restores the stronger pressure of 1.6.0 and earlier; lower values keep arcs and floor blood closer to the wound. It applies immediately and is local cosmetic only.
- **Exit Wound Spatter Enabled** adds blood on surfaces behind bodies that a bullet actually exits. It requires **Blood Effects Enabled**, is inactive on headless, and is local cosmetic only: Fika does not synchronize it and it sends no packets. Disabling it restores the game's original back-spatter.
- **Entry Back Spatter Enabled** blows blood back toward the shooter when a bullet enters flesh: a small fine spray and scattered droplets within about a metre, mostly on the floor in front of the target. Rounds that stop inside the body, head hits and high-energy rounds throw more, corpses half as much, and a round that goes through worn armor throws only a few droplets (armor that stops it throws none). It requires **Blood Effects Enabled** and **Procedural Environment Blood**, is inactive on headless, and is local cosmetic only.
- **Living Bot Leg Severing** also requires **Dismemberment Enabled**. Bullet buildup starts only on a leg already at zero HP; the hit that blacks it contributes nothing. The default living threshold is 24 N s, separate from the 12 N s corpse threshold. Healing or completed treatment resets living buildup. Explosion cuts use damaging leg hits and distance instead.
- **Living Leg Severing For Bosses And Special AI** is off by default. Ordinary scavs and AI BEAR/USEC PMCs are eligible; special AI roles are protected unless enabled. **Living Leg Severing From Explosions Only** can disable bullet-based living cuts.
- Severed stumps cause four times native heavy-bleeding health loss. Bandages, tourniquets, stims and passive healing cannot stop this condition; actual completed surgery is required. Disabling severing prevents new injuries while preserving existing ones. See the [living severing guide](docs/Living-Bot-Leg-Severing.md) for details.
- **Automatic Headgear Detachment** is enabled by default. Disable it to keep equipment on corpses while retaining head wounds.
- **Ragdoll Sleep Time** defaults to five seconds; bodies may settle earlier. **Localized Ragdoll Physics** enables standalone corpse simulation and preserves or restores native physics on backend failure.
- **Procedural Environment Blood** (on by default) draws floor and wall blood with Rupture's GPU stain shader: drops, pools that grow where blood keeps landing, runs on walls, exit-wound spatter, bloody footprints from anyone who walks through a fresh pool, smears under dragged or sliding corpses and gibs, blast sprays around bodies, drips under fresh hits and light bleeders, pools that seep out under corpses (bigger the more damage the body took), and drying from red to brown. Rain thins, spreads and eventually washes away blood under open sky, and wet ground rewets it. **Procedural Blood Drying Time** (300 s) sets how long a thin film takes to dry. Each stain is one small GPU record instead of a game decal stamp. **Procedural Environment Blood Capacity** (32,768 stains) applies from the next raid. Turning it off, or a missing shader, returns to the game's decals. Both settings are local cosmetic only and inactive on headless.
- **Blood | Debug → Stress Test** (advanced) paints a chosen number of EFT blood decals or Rupture stains evenly over every surface around the camera, and clears all blood, for comparing their GPU cost with your own frame captures.
- **Maximum Ground Decals** changes the game's static decal capacity (static impact marks, plus all blood while **Procedural Environment Blood** is off) when the next world loads.
- **Procedural Body Wounds** (on by default) draws bullet holes and blood on bodies, clothing and gear with Rupture's wound shader instead of painted textures: entry and exit wounds, dents with bared metal where a round hit armor, torn holes in packs and rigs, blood that soaks into cloth, runs down and dries. Wounds follow the skin as it bends and stay on severed parts. A wounded mesh costs about 0.15 MiB of video memory instead of its own texture, and the game creates 16 body decal textures at raid start instead of 128. It replaces the body wounds of HollywoodFX's **Wound Decals on Bodies** too. Your own body, blood soaking through clothing, and the few meshes the shader cannot draw on keep the game's textures. It requires **Blood Effects Enabled**; turning it off removes the wounds drawn so far and hands painting back to the game. A changed texture count applies from the next raid.
- **Maximum Body Decal Resolution** (default 512) limits the size of the textures that hold blood and bullet holes on bodies and gear. The game keeps one per painted mesh and creates 128 when a raid loads (16 with **Procedural Body Wounds**): about 128 MiB at 512, or 512 MiB at the 1024 that HollywoodFX's **Wound Decals on Bodies** asks for. Choose 1024 to get HollywoodFX's sharper wounds back, or 256 to save more video memory. It applies from the next raid.
- **Persistent Casing Physics** retains up to **4,096 casings** by default. Lower capacity to reduce load; zero or disabling the feature releases retained casings. Casing settings and motion are local and inactive on headless.

In Fika, a graphical host controls shared settings. A headless host normally adopts the requesting client's settings for that raid and distributes them to other clients. Enable **Force Headless Configuration** on headless to use its own settings instead; changes take effect next raid. These temporary overrides preserve saved preferences. Diagnostics, machine-specific settings, **Enable Corpse Prediction**, **Blood Stream Pressure**, **Exit Wound Spatter Enabled**, **Entry Back Spatter Enabled**, **Maximum Body Decal Resolution**, **Procedural Body Wounds** and the procedural environment blood settings remain local.

**Enable Corpse Prediction** (Multiplayer, on by default) makes a Fika client simulate its hits on corpses immediately, until the host's corpse motion arrives. Off, corpses show only the host's motion and react about 0.15-0.2 s after the hit, while blood, wounds and dismemberment stay immediate.

## Limitations and troubleshooting

- Complex clothing, many simultaneous injuries and dense casing piles can cause substantial frame spikes. Historical fixture measurements are collected in the [performance guide](docs/PERFORMANCE.md); they are not a promise of raid FPS improvements.
- Unsupported meshes may skip a wound or cut. Failed limb reconstruction retains the intact limb and its hit collider. Head wounds are limited to four successful wounds per corpse.
- Fika synchronizes injury decisions and corpse/weapon motion; wound geometry, blood, stains and detached limb motion are generated locally. Appearance can differ between clients, and initial corpse synchronization can take a few frames. On clients, host-simulated corpse motion plays back slightly behind the host (about 50–250 ms, depending on connection jitter) so it stays smooth; a death that reaches a client late plays its fall from the start and briefly runs up to 30% faster to catch up. Other historical injuries are not generally replayed for late joins; living severed-bot state is refreshed periodically.
- Other gore, corpse or physics mods may conflict. Rupture requests HollywoodFX's existing exclusions for overlapping effects, but compatibility with every version or mod combination is unverified.
- BodyDragging requires a compatible consumer adapter to use Rupture's corpse control; installing Rupture alone does not integrate it.
- Mixed Rupture releases do not disconnect Fika players. A peer without a compatible release is treated as having no Rupture for synchronized features, as described under Fika above. If Fika is present and Rupture's adapter cannot initialize, Rupture stops initialization and logs the failure.

For headgear or pickup failures, keep complete BepInEx logs from the host/headless and affected clients, including the victim, approximate kill time and whether pickup was from the corpse or floor. `Headgear audit` warnings are available with debug logging off. Enable **Enable Debug Logging** when collecting additional diagnostics. See the [runtime checklist](docs/RPT-Ragdoll-Runtime-Inspection.md) for reproduction scenarios and unresolved live checks.

## Development and license

Build inputs, checks and packaging requirements are in [development setup](docs/DEVELOPMENT.md). Implementation references are in the [architecture guide](docs/ARCHITECTURE.md), [corpse-control API](docs/CORPSE-CONTROL-API.md) and [physics ownership contract](docs/RPT-External-PhysX-Architecture.md).

Rupture-authored source, documentation and assets are licensed under [MIT](LICENSE). Required third-party notices remain with their dependencies and runtime distribution.
