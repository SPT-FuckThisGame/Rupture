# Procedural environment blood

Status: in the plugin, on by default (**Procedural Environment Blood**). Live raid appearance and GPU cost are not yet validated. With the setting off, while the bundle is still loading, or when the shader cannot run, environment blood uses EFT's static decal pool (see [blood](ARCHITECTURE-BLOOD.md)).

## Why

Every stock stamp is 24 vertices pasted into EFT's shared `ManagedMesh` and costs main-thread time per stain, and capacity is a ring of `MaxDecals`. Here a stain is one 64-byte record in a GPU buffer. All records are drawn with one procedural indirect draw, and the shader derives the shape, growth, runs and drying from the record, its age and its seed. The CPU only writes a record when blood lands, or rewrites one when a pool absorbs more blood.

## Files

| File | Role |
|---|---|
| `unity/RuptureWound/Assets/Rupture/ProceduralBlood.shader` | `Rupture/ProceduralBlood`: box projector per record, procedural stain, G-buffer output. Shipped alone in `rupture-blood.bundle` |
| `unity/RuptureWound/Assets/Rupture/BloodStreams/BloodSplatRenderer.cs` | `BloodSplat` record, ring buffer, dirty-range upload, `AppendDraw(CommandBuffer)`. Linked into the plugin |
| `unity/RuptureWound/Assets/Rupture/BloodStreams/BloodStainWriter.cs` | Impact → record: splats, spatter, pool formation and feeding. Linked into the plugin |
| `src/Rupture/Dismemberment/Classes/BloodStreams/EnvironmentBlood.cs` | In-game owner: renderer lifetime, per-camera command buffers, blood clock, fallback |
| `unity/RuptureWound/Assets/Rupture/BloodStreams/ProceduralBlood{Preview,Scene,Window,Verification}.cs` | Editor fixture: camera command buffers, test scene and scenario, scrubber window, batch checks |
| `unity/RuptureWound/Assets/Editor/BuildRuptureBloodBundle.cs` | Builds and reopens `rupture-blood.bundle`, records bundle and shader source hashes |
| `scripts/Test-ProceduralBlood.ps1` | Builds `artifacts/ProceduralBloodUnity`, runs the batch checks, writes captures; `-BuildBundle` then builds the bundle into `assets/bundles` |

## Record (`BloodSplat`, 64 bytes)

| Field | Meaning |
|---|---|
| `Position`, `Normal` | Hit point and surface normal |
| `Radius` | Impact radius for splats, final radius for pools, spray extent for spatter (m) |
| `SpawnTime` | On the `_RuptureBloodTime` clock; a record is invisible before it |
| `Flow` | Travel direction of the impacting blood, projected onto the surface |
| `Volume` | 0..1; drives thickness, crown, satellite count and runs |
| `Seed` | Shape, crown spikes, satellites, runs |
| `Kind` | 0 splat (drop, drip), 1 pool, 2 spatter (high-velocity spray) |
| `Stretch` | 1 / sin(impact angle) |
| `Growth` | Pool growth time constant (s) |

Globals: `_RuptureBloodTime`, `_RuptureBloodDryTime` (s until a thin film is dry), `_RuptureBloodCullDistance`, and EFT's `_ThermalVisionOn`.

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
- **Runs**: on surfaces steeper than about 20°, splats and spatter cores with volume above 0.2 grow 1–4 rivulets downhill. Each rivulet's length eases in over a few seconds, it wobbles, tapers, and ends in a bead.
- **Material**:
  - Thickness drives opacity, depth of colour and the liquid normal. The normal is the decal plane, tilted by the thickness gradient, so drops look domed and pools get a meniscus; spray specks are almost flat.
  - Colour is a deep maroon close to the HollywoodFX textures (opaque red channel about 0.16–0.21).
  - Drying runs over `DryTime × (0.2 + 1.3 × thickness)`, so thin films dry first: maroon → brown-black, smoothness 0.95 → about 0.2, a darker drying rim, and an opaque crust.
  - Thermal uses EFT's `_Temperature` remap, scaled down as the stain dries, so fresh blood reads hot and cools.

## Fixture

```powershell
pwsh -NoProfile -File scripts/Test-ProceduralBlood.ps1
```

Captures and `verification.json` go to `artifacts/ProceduralBloodUnity/BloodVerification`. For interactive work, open that project in Unity 2022.3.43f1 and use **Tools > Rupture > Procedural Blood Fixture**:

- build the scene;
- scrub or play the clock, from −1 s to 900 s;
- set dry time;
- toggle thermal;
- jump to the eight views;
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

Last run, 2026-12-13: 23/23 passed, 105 records (three of them spatter), RTX 4090 / D3D11, about 6–20 s once the project is imported. Nothing here measures in-game cost (spatter is the most expensive kind: up to 27 grid cells plus 12 streaks per pixel), EFT's real G-buffer, stencil masking of characters, or other mods (HollywoodFX, NVG/thermal post).

## In-game integration

- **Drawing**: [EnvironmentBlood](../src/Rupture/Dismemberment/Classes/BloodStreams/EnvironmentBlood.cs) subscribes to `Camera.onPreCull` and attaches its own command buffer at `BeforeLighting` to each camera EFT draws static decals on: the main camera (`CameraManager.Instance.Camera`) and cameras tagged `OpticCamera`, deferred only, while `EFTHardSettings.DEFERRED_DECALS_ENABLED` is set. The buffer is recorded once per camera, re-recorded only when the camera's HDR flag changes, and repeats EFT's recording: its own `_NormalsCopy` blit of GBuffer2, the four targets, the indirect draw. It does not piggyback on EFT's static buffer, because `DeferredDecalRenderer.CanBeRendered` skips cameras until EFT has a decal mesh. The `LIGHTPROBE_SH` variant is enabled, as on EFT's decals. Character stencil masking is not used: whether EFT's own decals mask characters is unverified (the KB note records an ambiguous serialized stencil state), and pools are confined to a few centimetres of their plane.
- **Clock**: `_RuptureBloodTime` is `Time.realtimeSinceStartup`, the clock the blood stream system already schedules impacts with. Dry time 300 s, cull distance 150 m.
- **Emission**: `PulsatingBloodStreamSystem.UpdateDecals` keeps its arrival timing and writes one record per landed impact instead of 1–6 stamps. Every queued impact carries its impact velocity (launch velocity plus gravity over the flight time), which sets `Flow` and `Stretch`.
  - Streams (heavy bleeding, kill streams, stumps, post-mortem flows) launch visual parcels at 50 Hz and trace a reference parcel's landing every 120 ms, or 55 ms under heartbeat pressure. With procedural blood every traced landing becomes a stain (about 8 per second, up to 18 under pressure); EFT stamps keep the old 0.75–1.65 s timer. Each stain stands for the flow of one trace interval: its radius is 0.6–0.85 of the old stamp-era size and its pool feed is a rate times that interval. A heartbeat burst is one 1.8× larger, fuller splat.
  - Limits for procedural stains: 64 per frame and 512 per second, shared; spatial suppression only drops repeats within 2.5 cm and 0.1 s. EFT stamps keep 3/frame, 12/s and the 0.22 m / 0.65 s cells (0.10 m / 0.24 s for dismemberment flows). The impact queue holds 512.
  - EFT's own heavy-bleeding stamps (one `EmitBleeding` under each heavily bleeding player every 1–3 s, `EffectsCommutator.UpdatePlayersBleedings`, KB note `effects/heavy-bleeding-floor-decals.md`) are skipped by a Harmony prefix while procedural blood is drawing and Rupture blood effects are on. Rupture's drops replace them. Bleeders without a rendered stream (beyond the nearest 24, or human heavy head wounds, which never get a stream) then leave no floor blood.
  - Exit spatter: the wall hit along each exit direction becomes one spatter record. Its extent grows with exit strength (0.18–0.5 m) and with distance (×0.75 at the body, ×1.35 at 3 m); its volume falls with distance. Cone droplets that land inside that extent are dropped, because the spatter draws its own droplets; the rest become small splats.
  - Pools: every floor drop (normal.y ≥ 0.7) adds feed to a 0.25 m cell. Feed per second of flow: stump flows 0.8 × strength, kill streams 0.35, heavy bleeding 0.12; plus 0.15 × strength per heartbeat burst; light-bleeding drips 0.04 each. Feed 1 starts a pool at the cell's centroid (about 1.3 s of a full stump flow). Later floor drops within its radius (+8 cm, same plane) are absorbed with no new record; the pool's radius becomes 0.16 × √volume (0.1–1.1 m), and its spawn time and growth constant are moved so the visible edge stays continuous. A pool stops absorbing after 30 s without feed. Cells forget after 20 s, so a walking bleeder leaves a trail of drops and a standing one pools up.
- **Capacity**: **Procedural Environment Blood Capacity**, default 32768 records (2 MiB, range 256–131072), ring-replaced oldest first; a pool whose slot was overwritten is forgotten. Changing it applies from the next raid.
- **Fallback**: with the setting off, while the bundle is still loading, or when creating the renderer fails (logged once), impacts paint EFT's stamps exactly as before. Turning the setting off mid-raid removes the current stains.
- **Lifetime**: raid end and disabling blood clear the records and detach every camera buffer; plugin shutdown releases the GPU buffers. Destroyed scope cameras are pruned when the next camera attaches.
- **Fika**: a local cosmetic. Every peer paints its own stains from the impacts it simulates; no packets, no protocol change.

EFT targets used (EFT 0.16.9.40743, verified 2026-12-13 by decompiling Assembly-CSharp): `DeferredDecals.DeferredDecalRenderer.CanBeRendered` / `UpdateBuffer` / `OnPreCullCameraRender` (read only, the camera rule and the recording repeated here), `EFT.CameraControl.CameraManager.Instance.Camera`, `EFTHardSettings.DEFERRED_DECALS_ENABLED`, and `Systems.Effects.EffectsCommutator.UpdatePlayersBleedings()` (public instance, no parameters; skipping Harmony prefix in `ImpactHooks`, verified from IL the same day).
