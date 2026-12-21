# Ragdoll rig baseline (EFT joint values in Rupture's PhysX bridge)

Measured 2026-12-21 with `scripts/Test-RagdollRig.ps1` on HEAD `2c976f6` plus the uncommitted fixture, native bridge `rpt_physx_bridge.dll` sha256 `4acd654faf32…`, EFT 0.16.9.40743. Game facts the fixture relies on are in the knowledge base: `physics/human-ragdoll-joints-and-bodies.md`, `physics/human-ragdoll-joint-axes.md` and `physics/human-ragdoll-construction.md` in `$TARKOV_KB`.

## What the fixture runs

- **Rig.** The 12 bodies, 11 `CharacterJoint`s and 27 corpse colliders of `PlayerSuperior.prefab` (`tests/Unity/RagdollRigData.cs`, generated). They carry the `CorpseRagdoll.Start` overrides: projection on, preprocessing off, `massScale = parent / child mass`, `maxDepenetrationVelocity` 4. Physics settings follow EFT's ProjectSettings: 3 position and 1 velocity solver iterations, sleep threshold 0.005, bounce threshold 2, maximum angular speed 7.
- **Simulation.** Production `ActorSnapshot.CaptureBody`, `JointSnapshot.Capture` and `NativeScene` run in a fresh scene per run. The scene settings are the ones the raid bootstrap logs (PGS, patch friction, flags 0x42). Steps are 60 Hz for 8 s.
- **Not modelled.** The 0.45 s residual angular drive, root-velocity transfer, the weapon body, drag and handoff.

Configurations:

| config | joint limits centred on |
|---|---|
| `eft-capture` | the death pose, as production does (`ShadowRagdollWorld.ResolveJointReference`) |
| `eft-bind` | the authored bind pose, as EFT's pool-time joints are [INFERENCE: pooled objects are not re-created after `Remove()`] |

## Findings

**CONFIRMED: twist sign rule, in both engines.** For each joint, a child spun about its twist axis stops at `-lowTwistLimit` for +θ and at `-highTwistLimit` for -θ. All 11 joints match in Rupture's bridge and in Unity's own PhysX, so the bridge reproduces EFT's limits. One difference: Unity rebounds off a limit at 0.1 to 1.6 rad/s despite bounciness 0, while the bridge stops dead.

**CONFIRMED: `Joint.massScale` multiplies the inverse mass, in both engines.** A 1 kg body at 1 m/s is locked to a resting 10 kg body. With `massScale` 10 on the light body, the pair ends at 0.0099 m/s; unscaled, it ends at 0.0909. EFT's `massScale = connectedBody.mass / mass` therefore makes a lighter child even lighter in the joint solve: its effective mass becomes `m_child² / m_parent` (calf 2.67 kg against a 6 kg thigh, thigh 3.27 kg against the 11 kg pelvis). This copies the sample script in Unity's `Joint.massScale` page, whose explanation says the opposite of what the engine does.

**CONFIRMED: the bind pose is not anatomical neutral.** Bind knees are flexed 32° and elbows 37°, and the upper arms are raised 74° from hanging. EFT's limits are relative to that pose, which gives these anatomical ranges:

| joint | EFT range relative to bind | anatomical flexion range | typical passive range |
|---|---|---|---|
| knee | -10 / +80 | 22° to 112° | 0° to ~140° |
| elbow | -25 / +135 | 12° to 172° | 0° to ~145° |

So EFT knees can never straighten and stop short of a full bend. Elbows never straighten either, but can fold about 25° past a real elbow. Neither joint hyperextends.

**Production makes that worse.** Rupture centres limits on the death pose, so a bent limb at death shifts the whole range. In the rifle-pose scenarios the knees could not get below 42° (right) and 57° (left), nor the elbows below 49° to 52°. Centred on bind, the same deaths reach 19° to 21° at the knees. Elbows reach 11° to 14° where the fall extends them (`chest-run`, `stairs`).

**Impact stretch is large and short.** Peak anchor gaps are 5 to 10 cm in every fall or shot, mostly at the knees. At rest the gaps are 0.15 to 0.5 cm. [INFERENCE] 3 solver iterations, and children made lighter by `massScale`, let the solver lose the knees during impacts; neither cause has been isolated yet.

**Hard limits slam.** Each death reaches a limit at more than 3 rad/s 8 to 36 times. This doesn't apply to the gentle supine drop, which slams once.

**Corpses settle slowly.** Within 8 s, all bodies were asleep in only 4 of 16 runs, at 4.5 to 7.5 s. The rest kept small residual motion, averaging up to 0.09 rad/s per body over the last second. The pelvis bounces once or twice per fall.

Per-run numbers (pelvis bounces, slams, worst overshoot per joint, final pose, and the anatomical targets each run met) are in the fixture's `summary.md` and `verification.json`.

## Consequences for the anatomy work

- Anatomical limits need a fixed anatomical reference: the bind pose plus the measured bind offsets (knee 32°, elbow 37°). The death pose doesn't work as that reference. With a fixed reference, the per-death joint reference packet Fika sends would no longer be needed for limits.
- The knee and elbow ranges must be widened toward full extension (0° to 5° hard), not narrowed.
- Making `massScale` 1, or inverting it to `m_child / m_parent`, and raising solver iterations are the cheapest levers against impact stretch. Measure them before correcting the segment masses.

All three went into production; see [ragdoll-anatomy.md](ragdoll-anatomy.md). The fixture's `eft-capture` configuration keeps the behaviour measured above as the comparison baseline.
