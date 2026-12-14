# Procedural environment blood

Status: in the plugin, on by default (**Procedural Environment Blood**). The base look (drops, pools, runs, spatter, drying) was validated in a raid on 2026-12-13; footprints, smears, blast sprays, gib splats, the bleeder drops and rain are fixture-tested only. GPU cost is measured in the fixture (below), not in a raid. With the setting off, while the bundle is still loading, or when the shader cannot run, environment blood uses EFT's static decal pool (see [blood](ARCHITECTURE-BLOOD.md)).

## Why

Every stock stamp is 24 vertices pasted into EFT's shared `ManagedMesh` and costs main-thread time per stain, and capacity is a ring of `MaxDecals`. Here a stain is one 80-byte record in a GPU buffer. All records are drawn with one procedural indirect draw, and the shader derives the shape, growth, runs and drying from the record, its age and its seed. The CPU only writes a record when blood lands, or rewrites one when a pool absorbs more blood.

## Files

| File | Role |
|---|---|
| `unity/RuptureWound/Assets/Rupture/ProceduralBlood.shader` | `Rupture/ProceduralBlood`: box projector per record, procedural stain, G-buffer output. Shipped alone in `rupture-blood.bundle` |
| `unity/RuptureWound/Assets/Rupture/BloodStreams/BloodSplatRenderer.cs` | `BloodSplat` record, ring buffer, dirty-range upload, `AppendDraw(CommandBuffer)`. Linked into the plugin |
| `unity/RuptureWound/Assets/Rupture/BloodStreams/BloodStainWriter.cs` | Impact → record: splats, spatter, footprints, smears, pool formation and feeding, wet-pool queries. Linked into the plugin |
| `src/Rupture/Dismemberment/Classes/BloodStreams/EnvironmentBlood.cs` | In-game owner: renderer lifetime, per-camera command buffers, blood and rain clocks, fallback |
| `src/Rupture/Dismemberment/Classes/BloodStreams/BloodTracks.cs` | Footprints, corpse drag smears, gib landings and slides, blast sprays, drops under bleeders without a rendered stream |
| `unity/RuptureWound/Assets/Rupture/BloodStreams/ProceduralBlood{Preview,Scene,Window,Verification}.cs` | Editor fixture: camera command buffers, test scene and scenario, scrubber window, batch checks |
| `unity/RuptureWound/Assets/Editor/BuildRuptureBloodBundle.cs` | Builds and reopens `rupture-blood.bundle`, records bundle and shader source hashes |
| `scripts/Test-ProceduralBlood.ps1` | Builds `artifacts/ProceduralBloodUnity`, runs the batch checks, writes captures; `-BuildBundle` then builds the bundle into `assets/bundles` |

## Record (`BloodSplat`, 80 bytes)

| Field | Meaning |
|---|---|
| `Position`, `Normal` | Hit point and surface normal |
| `Radius` | Impact radius for splats, final radius for pools, spray extent for spatter, half the sole length for footprints, half the width for smears (m) |
| `SpawnTime` | On the `_RuptureBloodTime` clock; a record is invisible before it |
| `Flow` | Travel direction of the impacting blood, walking direction of a footprint, drag direction of a smear; projected onto the surface |
| `Volume` | 0..1; drives thickness, crown, satellite count and runs |
| `Seed` | Shape, crown spikes, satellites, runs |
| `Kind` | 0 splat (drop, drip), 1 pool, 2 spatter (high-velocity spray), 3 footprint, 4 smear |
| `Stretch` | 1 / sin(impact angle); for footprints 1 + toe-off slip |
| `Growth` | Pool growth time constant (s) |
| `RainAtSpawn` | The rain clock when the stain landed |
| `Length` | Smear length back from `Position` (m) |
| `Side` | Footprint side: −1 left (mirrored), +1 right |

Globals: `_RuptureBloodTime`, `_RuptureBloodDryTime` (s until a thin film is dry), `_RuptureBloodCullDistance`, `_RuptureBloodRainTime` (rain clock), and EFT's `_ThermalVisionOn`, `_WeatherDepthMap`, `_MapStart`, `_MapScale`, `_SurfaceWetBias` and `_SurfaceWetIntensity`.

## Rendering contract

The output follows EFT's static decal shader (KB note `effects/deferred-decal-shader-gbuffer-contract.md` in `$TARKOV_KB`):

- GBuffer0 albedo, GBuffer1 F0 and smoothness, GBuffer2 world normal, and RT3 ambient (SH9 of the surface normal × albedo, gamma-encoded; `exp2(-x)` without HDR).
- Every target is blended SrcAlpha/OneMinusSrcAlpha with its own coverage.

Deliberate differences from stock:

- GBuffer0/2/3 alpha is preserved, so material occlusion survives.
- The surface-agreement test fades between 0.45 and 0.75, instead of a hard cut at 0.8.
- Back faces are drawn with ZTest GEqual, so a camera inside a box still sees the stain.
- Pools are confined to ±2–3 cm of their own plane, so they stop at curb and ledge edges.
- RT1 alpha is both the blend factor and the stored smoothness. The shader writes `coverage × sqrt(smoothness)`, so a fully covered pixel lands near the target smoothness whatever the floor's value.

The fixture records the same command buffer as EFT's `DeferredDecalRenderer.UpdateBuffer`: copy GBuffer2 to `_NormalsCopy`, bind the four targets with camera depth, draw. It attaches at `BeforeReflections` instead of `BeforeLighting`. EFT computes ambient and probe reflections after lighting from the G-buffer (Custom Ambient; KB note `rendering/surface-wetness-and-screen-ambient-gbuffer.md`); stock Unity reflects before `BeforeLighting`. That EFT's own deferred reflection pass contributes nothing on top is UNVERIFIED.

## Stain model

- **Splat**: an ellipse stretched by `Stretch` along the travel direction, plus:
  - an irregular crown of 7–15 spikes, weighted toward the front for oblique hits;
  - noise on the edge;
  - 2–10 satellite droplets, thrown radially for perpendicular hits and ahead of the stain for oblique ones;
  - a 120 ms spread when it lands.
- **Pool**: smooth union of seeded metaballs. It grows as `R·(1 − e^(−age/Growth))` through world-fixed edge noise, so the front advances instead of the outline swimming. On slopes it drifts and stretches downhill.
- **Spatter**: for through-shots and exit wounds. The look follows HollywoodFX's wall blood atlas: a dense dark core, short streaks and a cloud of drops over a mist. In detail:
  - a clumpy core of seeded metaballs, broken up by two noise scales;
  - 3–12 streaks: short wedges leaving the core from points on its rim (not one shared centre), radial with jitter, mostly short with a few long ones, breaking into dashes toward the tip and often ending in a teardrop;
  - three jittered-grid droplet layers (medium drops, specks, fine mist). Drop sizes follow a power law, drops carry tails pointing away from the origin, and their density falls off as a Gaussian lobe that is pushed forward and stretched for oblique hits;
  - a faint aerosol haze under the whole spray.

  Grid cells smaller than about 3–5 pixels are replaced by their expected coverage instead of rendering as sparkling specks. On walls, the core grows runs.

  Spatter lands in place and never scales. Material near the origin arrives first and the outermost drops about 60 ms later. Each drop spreads around its own centre over 25 ms, the core fills in over 50 ms, and streaks are drawn outward over 40 ms.
- **Footprint**: a shoe sole about 29 cm long: ball and heel pads joined along the outer edge, mirrored for the left foot. A sole full of blood prints solid; as it runs out only the chevron tread lugs and the pressure points (ball, heel) transfer, patchily. Running steps smear forward at the toe.
- **Smear**: a band running back from `Position` over `Length`, with a wandering edge, streaks along the drag and gaps where the body lifted off the floor. Consecutive segments of one drag join end to end.
- **Runs**: on surfaces steeper than about 20°, splats and spatter cores with volume above 0.2 grow 1–4 rivulets downhill. Each rivulet's length eases in over a few seconds, it wobbles, tapers, and ends in a bead.
- **Material**:
  - Thickness drives opacity, depth of colour and the liquid normal. The normal is the decal plane, tilted by the thickness gradient, so drops look domed and pools get a meniscus; spray specks are almost flat.
  - Colour is a deep maroon close to the HollywoodFX textures (opaque red channel about 0.16–0.21).
  - Drying runs over `DryTime × (0.2 + 1.3 × thickness)`, so thin films dry first: maroon → brown-black, smoothness 0.95 → about 0.2, a darker drying rim, and an opaque crust.
  - Footprints, smears and spatter are thin films; splats and pools are domed liquid.
  - Thermal uses EFT's `_Temperature` remap, scaled down as the stain dries, so fresh blood reads hot and cools.

- **Rain**: exposure is EFT's own wetness test (KB `rendering/surface-wetness-and-screen-ambient-gbuffer.md`): the point's normalised height against the top-down rain cover map `_WeatherDepthMap`, softened by `_SurfaceWetBias`. Before EFT has rendered that map, everything counts as sheltered. Under open sky:
  - `wash = rain since the stain landed / 240 rain-seconds` (the rain clock integrates EFT's `_RainIntensity`, so 4 minutes of full rain or 8 of medium). The stain thins, its colour lightens to a watery red, a diluted halo spreads up to half its radius beyond the edge, and coverage fades out from wash 0.6 to 1, when the stain is gone. A spray's halo grows only from its core, streaks and runs: its droplets are found by a grid-cell search whose distance is valid only near each drop, so a halo around them would end in cell squares. Instead the whole spray dissolves into a broad, uneven diluted film (the spray density at 1.4 × its radius, broken up by noise), the look the per-drop halos merged into. Small blood dissolves first: within about 1.2 cm of an edge, blood washes up to 2.2× as fast as deep inside a large stain (unresolved specks at the full 2.2×), so fine droplets vanish in roughly the first half of the wash, larger drops shrink from their rims, and cores and pools go last. Every box grows by the widest halo the rain since landing allows (`HaloMargin`), and the halo fades out before a box face as a guard.
  - `_SurfaceWetIntensity` (EFT's lagged surface wetness) rewets blood: drying is held back by up to 80 % and the surface turns glossy.

## Fixture

```powershell
pwsh -NoProfile -File scripts/Test-ProceduralBlood.ps1
```

Captures and `verification.json` go to `artifacts/ProceduralBloodUnity/BloodVerification`. For interactive work, open that project in Unity 2022.3.43f1 and use **Tools > Rupture > Procedural Blood Fixture**:

- build the scene;
- scrub or play the clock, from −1 s to 900 s;
- set dry time;
- toggle thermal;
- set rain since spawn and surface wetness (the fixture's stand-in cover map leaves x < −1 m under open sky and covers the rest);
- jump to the ten views;
- Shift+click to place the selected kind (splat, pool or spatter). Splats and spatter get their elongation from the view angle.

The batch run checks:

- For every view, all records before their spawn time leave the frame byte-identical to a render without the draw.
- Blood is visible in every view.
- The pool grows (22/45/120 s).
- Wall runs extend (8/45 s).
- Spatter lands in place: coverage grows over 10–300 ms, and pixels covered at 25 ms stay covered.
- Drips pool up (in-game `BloodStainWriter`): 40 jittered floor drips start one pool after 5 records and add no further records while its radius grows; wall drips never pool.
- Blood browns (redness at 45 vs 900 s).
- Thermal cools.
- The LDR encoding path stays sane.
- Rain dilutes (lighter after 100 rain-seconds), washes away (under a tenth of the pixels after 300), spares sheltered blood, and a wet surface rewets dried blood (redder).

Last run, 2026-12-13: 31/31 passed (ten views, including footprints and a joined drag smear), RTX 4090 / D3D11. Nothing here covers EFT's real G-buffer, stencil masking of characters, or other mods (HollywoodFX, NVG/thermal post).

## GPU cost

`scripts/Test-ProceduralBlood.ps1 -Benchmark` renders the fixture at 1920×1080 HDR with and without the blood draw, eight frames back to back per one-pixel readback, and reports the median difference per frame (`BloodBenchmark/benchmark.json`). Last run, 2026-12-13, RTX 4090 / D3D11, records spread over a 9 × 4.5 m floor in a wide view. Absolute numbers move by up to 2× between runs with the GPU's clock state; compare variants interleaved in one session.

| Scenario | Records | Cost (ms) |
|---|---|---|
| Typical mix (77.5 % drops, 5 % pools, 7.5 % spatter, 7.5 % footprints, 2.5 % smears) | 2,000 | 1.26 |
| Same mix | 8,192 | 5.3 |
| Same mix, the whole default capacity in view | 32,768 | 12.4 |
| Same, all behind the camera (vertex work only) | 32,768 | 0.09 |
| Drops / pools / spatter / footprints / smears only | 2,000 each | 0.36 / 2.3 / 9.8 / 0.39 / 0.33 |
| Stress-test splats at EFT decal size (radius 0.225–0.4 m, about 20× overdraw) | 300 | 0.74 |
| Same at half that radius | 300 | 0.33 |
| 1,000 mixed stains under a close camera (overdraw) | 1,000 | 9.8 |

Splats were the in-raid stress test's weak spot (+1.7 ms for 4,096 EFT-sized splats where EFT's own decals cost +0.1 ms). Their box used to be a fixed 3 radii plus stretch, and every pixel in it evaluated the crown, the edge noise and all satellites. Now, interleaved in one session: stress 1.65 → 0.70 ms, half size 0.71 → 0.35 ms, drops-only 0.63 → 0.39 ms, typical mix 1.58 → 1.27 ms, with the same image:

- The vertex shader sizes the box from the record's own seeded crown, noise and satellite drops (`SplatBounds`), plus the widest rain halo the rain since landing allows (`HaloMargin`).
- The frame is built once per vertex and passed to the fragment shader as flat attributes instead of rebuilt per pixel.
- Beyond the farthest crown spike, noise and halo, the plain ellipse distance is a lower bound of the edge that changes nothing drawn, so the crown and the noise are skipped.
- A satellite drop sits at its reach from the centre: when the pixel's distance misses that ring (plus elongation and halo), the drop is skipped before its heading and trigonometry.


Cost scales with the pixels a stain covers, not with the record count: off-screen and culled records cost about 2.5 ns each, and a distant stain covers few pixels, so a separate distant path would save little. Large spatter dominates (about 4 µs per 0.3–0.9 m spray filling a good part of the view). Its evaluation therefore skips work that cannot reach the pixel: pixels beyond the longest streak where the spray has thinned out, the core's metaballs and noise far from it, streaks whose bounding reach misses the pixel (before any trigonometry), and droplet searches where the keep probability is below 1.5 %; droplets search 2 × 2 grid cells (drop size and tails are capped at 0.6 cells, which makes this exact). Floor sprays get a box no wider than the spray. Pixels on faces the stain does not lie on, and pixels with no stain outside the widest rain halo, end before the rain lookups. Together these cut spatter cost about 3× and the full-capacity case from 36 ms to 15 ms with the same look (spatter coverage within 0.5 %).

### In-raid comparison

The advanced section **Blood | Debug** has a stress test (`BloodStressTest.cs`) for comparing the procedural shader with EFT's own blood decals in a real scene, measured with an external capture (PresentMon GPU Busy, RenderDoc, Nsight):

- **Stress Test Stain Count** (4,096, 1–131,072) and **Stress Test Radius (m)** (10, 1–50) set the amount and a sphere around the camera.
- **Paint EFT blood** stamps that many static decals with `Effects.EmitBloodOnEnvironment` (every fourth) and `Effects.EmitBleeding` (the rest), inside one `BloodDecalBatch` upload scope. EFT keeps only the newest **Maximum Ground Decals** (shared with bullet holes); raise it before the raid for large counts.
- **Paint Rupture blood** adds the same number of procedural splats, no pool feed, with radius 0.6 × the decal's `DecalSize` half size (EFT's prefab: bleeding 0.3–0.6, clamped to 0.4; environment 0.225–0.32). A splat's core is a disc of its radius with spikes and drops out to about 2.7 radii, while EFT's texture fills part of its 2 × size square: at 0.6 both cover about the same blood; at 1 the splats are several times larger.
- **Clear all blood** empties the procedural writer and zeroes EFT's two blood meshes in `DeferredDecalRenderer._meshesDict` (degenerate projectors draw nothing, so EFT's command buffers stay valid). Bullet holes stay.

Points: ray origins uniform in the sphere, uniform directions, length 2 × radius, world mask without bodies, first hits inside the sphere kept, at most 24 attempts per stain. Uniform isotropic lines hit surfaces uniformly per area, so the stains spread evenly over every surface (except corners and enclosed pockets). The seed is fixed: painting both kinds from the same spot puts them on the same points. The raycasts are a one-off hitch on the button press.

## In-game integration

- **Drawing**: [EnvironmentBlood](../src/Rupture/Dismemberment/Classes/BloodStreams/EnvironmentBlood.cs) subscribes to `Camera.onPreCull` and attaches its own command buffer at `BeforeLighting` to each camera EFT draws static decals on: the main camera (`CameraManager.Instance.Camera`) and cameras tagged `OpticCamera`, deferred only, while `EFTHardSettings.DEFERRED_DECALS_ENABLED` is set. The buffer is recorded once per camera, re-recorded only when the camera's HDR flag changes, and repeats EFT's recording: its own `_NormalsCopy` blit of GBuffer2, the four targets, the indirect draw. It does not piggyback on EFT's static buffer, because `DeferredDecalRenderer.CanBeRendered` skips cameras until EFT has a decal mesh. The `LIGHTPROBE_SH` variant is enabled, as on EFT's decals. Character stencil masking is not used: whether EFT's own decals mask characters is unverified (the KB note records an ambiguous serialized stencil state), and pools are confined to a few centimetres of their plane.
- **Clock**: `_RuptureBloodTime` is `Time.realtimeSinceStartup`, the clock the blood stream system already schedules impacts with. Dry time is **Procedural Blood Drying Time** (default 300 s, 30–3600 s, applies at once to every stain); cull distance 150 m. The rain clock `_RuptureBloodRainTime` adds `_RainIntensity × frame time` every frame (gaps over 0.5 s count as 0.5 s); each new record stores it.
- **Emission**: `PulsatingBloodStreamSystem.UpdateDecals` keeps its arrival timing and writes one record per landed impact instead of 1–6 stamps. Every queued impact carries its impact velocity (launch velocity plus gravity over the flight time), which sets `Flow` and `Stretch`.
  - Streams (heavy bleeding, kill streams, stumps, post-mortem flows) launch visual parcels at 50 Hz and trace a reference parcel's landing every 120 ms, or 55 ms under heartbeat pressure. With procedural blood every traced landing becomes a stain (about 8 per second, up to 18 under pressure); EFT stamps keep the old 0.75–1.65 s timer. Each stain stands for the flow of one trace interval: its radius is 0.6–0.85 of the old stamp-era size and its pool feed is a rate times that interval. A heartbeat burst is one 1.8× larger, fuller splat.
  - Limits for procedural stains: 64 per frame and 512 per second, shared; spatial suppression only drops repeats within 2.5 cm and 0.1 s. EFT stamps keep 3/frame, 12/s and the 0.22 m / 0.65 s cells (0.10 m / 0.24 s for dismemberment flows). The impact queue holds 512.
  - EFT's own heavy-bleeding stamps (one `EmitBleeding` under each heavily bleeding player every 1–3 s, `EffectsCommutator.UpdatePlayersBleedings`, KB note `effects/heavy-bleeding-floor-decals.md`) are skipped by a Harmony prefix while procedural blood is drawing and Rupture blood effects are on. Rupture's drops replace them. The prefix keeps EFT's player list and 1–3 s timer: on each tick, a bleeder whose stream is rendered this frame is skipped (its stream drops its own blood), and any other (beyond the nearest 24, or human heavy head wounds, which never get a stream) gets one drop of 3–4.5 cm with 0.3 pool feed plus two small drops trailing behind its movement, where EFT's downward ray hits. A standing bleeder pools up after a few ticks.
  - Light bleeders: every 0.5 s the living players with a light-bleeding living wound and no heavy one are scanned; each drops one 12–22 mm splat (0.05 pool feed) every 3–6 s where a ray down from its feet hits, unless one of its streams is rendered.
  - Wound drips: every body hit that reaches flesh (the back spatter gates, armor penetrations included) queues 2–5 drops (2 + damage / 30, halved on corpses) that fall straight down from the hit point 0.1–1.8 s later, drifting with the victim's horizontal velocity: the first 18–28 mm, the rest 8–18 mm, 0.06 pool feed each (0.03 on corpses). The ray down runs when the drop lands. The queue holds 96 drops.
  - Seep pools: each hit on a living player adds its damage (at most 150 per hit) to that player's record and keeps the collider of the worst hit; records older than 120 s start over. At death the record sets the corpse's seep volume: 0.8 + 0.035 × damage, +3 for deaths by bleeding, explosion or landmine, +1 for melee, at most 14 (pool radius 0.16 × √volume, so about 0.25 m for one pistol round and 0.6 m for a riddled body). Once the corpse has settled, it seeps once a second while its pelvis stays within 10 cm of the last check: a first feed of 1.2 starts a pool under the worst wound (pelvis if none), then 15 % of what is left (at least 0.3) feeds it until the volume is spent, about 10–25 s. A moving corpse smears instead and resumes seeping, into a new pool, once it lies still.
  - Footprints: every 0.15 s each living player standing in a wet pool (fed within half the dry time) gets a fully bloody sole. Bloody soles print every stride of horizontal travel (0.6 m walking to 1.1 m running), alternating feet 9 cm either side of the body, pointing where the body faces (`Player.Transform` forward), so backpedalling and strafing leave forward-pointing prints; running forward above 4 m/s adds toe-off slip. Each foot has its own blood: the first print of either foot is full, and each print keeps 70 % of that sole's blood, so a trail runs about 14 prints (7 per foot) and fades from solid to tread-only. Jumps, teleports and steps still inside the pool print nothing. Bots, the local player and Fika observed players alike; up to 32 bloody soles.
  - Drag smears: every death starts watching the pelvis for the drying time, after a 2 s settle. Each 0.3 m of horizontal movement with the pelvis within 0.4 m of the ground at both ends (a drag, a slide, a blast push) writes a 32 cm wide smear segment. Blood starts full, falls by e^(−0.22 m⁻¹ · distance), refills when the body passes through a wet pool, and never drops below 0.3 × freshness. It does not depend on who moves the body (Rupture physics, `CorpseDragV1` consumers, handoff mods). Up to 48 corpses.
  - Gibs: severed limbs are watched for 10 s. A landing (falling faster than 2 m/s, then stopped or bounced) writes a 4–10 cm splat with 0.2 pool feed; sliding along the floor writes 10 cm smears every 0.25 m.
  - Blasts: `ExplosionSharedMethods.Explosion` (damaging explosives) and `Grenade.Explosion` (every peer) report the blast; repeats within 0.5 s and 1 m are ignored. Every body (living or dead, `Deadbody`/`HitCollider` colliders grouped by root) inside the damage radius with a clear line to the blast gets a 0.6–1.2 m floor spray pushed away from it (landing steeply, stretch about 1.5), three heavy splats under it, and 3–5 sprays on walls, crates or ceilings up to 3 m beyond it. A body sprays fully at most once per 1.5 s; repeat blasts on it in that window (explosive rounds) add only the three splats.
  - Exit spatter: blood is thrown along each exit direction at 4–16 m/s (by exit strength, +25 % for heavy exits) and flown with linear air drag (2.8/s) under gravity until its arc hits something, for at most 1.4 s. A close wall takes it almost straight on; in the open it falls to the floor behind the target, about 1.2 m for weak exits and 5–6 m for full-power rifle and heavy exits. Where it lands becomes one spatter record, stretched along its landing velocity. Its extent grows with exit strength (0.18–0.5 m; strength saturates at 1200 J or 70 damage of the exiting shots), then up to ×1.7 more for heavy exits (energy on a log scale up to 12× that, about 12.7×108, or damage up to 180, whichever is larger; heavy exits also throw up to 4 more droplets in a 5° wider cone), and with distance flown (×0.75 at the body, ×1.35 at 3 m); its volume falls with distance. Cone droplets fly the same way with stronger drag (3–5/s, so they fall shorter, about 0.6–3 m in the open); those that land inside a spatter's extent are dropped, because the spatter draws its own droplets, and the rest become small splats.
  - Entry back spatter: every body hit that reaches flesh (forward hit with damage, not blocked or deflected, not an armor plate) blows blood back along the bullet's incoming direction with 3.5/s air drag, mostly onto the floor in front of the target. The bulk, launched straight back at 1.2–2.2 m/s, lands as one small spray (spatter record, 0.1–0.26 m by energy, volume 0.3–0.6); droplets follow in a 40° cone at 0.8–2.6 m/s, landing within about 0.8 m. Droplet count is 6–12 by energy (saturating at 3000 J), ×1.6 for head hits, ×0.5 on corpses, ×1.5 when the round stops inside the body (no continuing child shot), at most 20; the spray grows with the same factors. A living target whose worn, intact armor covers the hit collider (`ArmorComponent.ShotMatches`) was penetrated, since EFT's armor roll (`Player.SetShotStatus`, via `BallisticCollider.Deflects` in `Shot.CreateFragments`) sets `BlockedBy` before the `ShotDelegate` runs: it gets 0.35× the droplets and no spray. One burst per target per 0.15 s. Each droplet is a 6–16 mm splat without pool feed. Procedural blood only; with EFT stamps it is skipped. Exit and back spatter share 12 stains per frame and 96 per second, and back droplets use the 2.5 cm procedural spacing instead of the exit decal cells.
  - Pools: every floor drop (normal.y ≥ 0.7) adds feed to a 0.25 m cell. Feed per second of flow: stump flows 0.8 × strength, kill streams 0.35, heavy bleeding 0.12; plus 0.15 × strength per heartbeat burst; light-bleeding drips 0.04 each. Feed 1 starts a pool at the cell's centroid (about 1.3 s of a full stump flow). Later floor drops within its radius (+8 cm, same plane) are absorbed with no new record; the pool's radius becomes 0.16 × √volume (0.1–1.1 m), and its spawn time and growth constant are moved so the visible edge stays continuous. A pool stops absorbing after 30 s without feed. Cells forget after 20 s, so a walking bleeder leaves a trail of drops and a standing one pools up.
  - Stacking: sprays and splats reaching 8 cm or more are large stains, the costly ones to draw (their boxes cover much of the screen and every covered pixel evaluates each one). The writer remembers the last 256. When a new large stain lands where 4 remembered ones on the same plane already overlap it (centres closer than half their summed reach), it replaces the oldest of them in place instead of adding a record. Repeated hits on one spot keep fresh blood with at most about 4 large stains stacked; the replaced stain disappears.
- **Capacity**: **Procedural Environment Blood Capacity**, default 32768 records (2 MiB, range 256–131072), ring-replaced oldest first; a pool whose slot was overwritten is forgotten. Changing it applies from the next raid.
- **Fallback**: with the setting off, while the bundle is still loading, or when creating the renderer fails (logged once), impacts paint EFT's stamps exactly as before. Turning the setting off mid-raid removes the current stains.
- **Lifetime**: raid end and disabling blood clear the records and detach every camera buffer; plugin shutdown releases the GPU buffers. Destroyed scope cameras are pruned when the next camera attaches.
- **Fika**: a local cosmetic. Every peer paints its own stains from the impacts it simulates; no packets, no protocol change.

EFT targets used (EFT 0.16.9.40743, verified 2026-12-13 by decompiling Assembly-CSharp): `EffectsCommutator._playerBleedingDecalTimes` (private `List<KeyValuePair<IPlayer, float>>`, injected into the bleeding prefix), `ExplosionSharedMethods.Explosion`, the `_RainIntensity`, `_WeatherDepthMap`, `_MapStart`, `_MapScale`, `_SurfaceWetBias` and `_SurfaceWetIntensity` shader globals (set by `RainController`, `DepthPhotograper` and `WetRenderer`), `Player.Position`, `Player.Velocity`, `Player.Transform.Original`, `PlayerBones.Pelvis`, `DeferredDecals.DeferredDecalRenderer.CanBeRendered` / `UpdateBuffer` / `OnPreCullCameraRender` (read only, the camera rule and the recording repeated here), `EFT.CameraControl.CameraManager.Instance.Camera`, `EFTHardSettings.DEFERRED_DECALS_ENABLED`, and `Systems.Effects.EffectsCommutator.UpdatePlayersBleedings()` (public instance, no parameters; skipping Harmony prefix in `ImpactHooks`, verified from IL the same day).
