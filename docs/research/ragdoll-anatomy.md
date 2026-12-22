# Anatomical corpse joints

Rupture replaces the joint limits of EFT's human corpse ragdoll with `HumanJointAnatomy` (`src/Rupture/Ragdolls/External/HumanJointAnatomy.cs`). It also gives every joint tone toward a neutral posture, sets the joints' mass scales to 1 and gives the bone bodies 8 position and 2 velocity solver iterations. Measured 2026-12-21 with `scripts/Test-RagdollRig.ps1` on HEAD `f77f05b` plus the uncommitted change, native bridge (ABI 12) sha256 `97bda90aaf7a…`, EFT 0.16.9.40743. The baseline these numbers improve on is in [ragdoll-rig-baseline.md](ragdoll-rig-baseline.md).

## What changed

- **Joint frames and limits** come from the anatomy table instead of the `CharacterJoint`s. Anchors, projection and breaking still come from EFT's joints. Corpse rigs, living falls and both kinds of jointed gibs use the table.
- **Fixed reference.** Ranges are tied to the authored bind pose (`PlayerSuperior.prefab` body rotations, embedded in the table), not to the pose a body died in. Every peer builds identical joints, so the protocol-18 joint-reference packet is gone (impact protocol 20).
- **Mass scales 1.** EFT's `massScale = parent / child` scales the child's inverse mass, making light children lighter still (see the baseline).
- **8/2 solver iterations** on every ragdoll bone body (`ShadowRagdollWorld.UseRagdollSolverIterations`), instead of EFT's 3/1.
- **Hard stops** at every limit; see [End-feel springs](#end-feel-springs) for why limit springs don't work.
- **Tone.** Each joint has twist and swing acceleration drives toward the NASA-STD-3000 neutral body posture. Their natural frequency is 4 rad/s in the middle of a range and rises quadratically to 32 rad/s over the last 40 % of the way to each limit, damped at 1.25 of critical. This is the progressive end-feel. The middle-of-range pull eases out over 2 s after death; the end-feel and the damping stay. The native bridge updates the drives every substep (ABI 12), skips sleeping and kinematic islands, and yields to a dying-phase drive until that has faded below 20 % strength. The tables up to [TGS solver](#tgs-solver) were measured with the earlier tone (2 → 32 rad/s from 75 %, constant); the current defaults are in [Dying phase and fading pull](#dying-phase-and-fading-pull).
- **Dying phase.** For up to a second after death each joint holds its death pose and lets go on its own schedule; see [Dying phase and fading pull](#dying-phase-and-fading-pull).

## Ranges

Passive adult ranges chosen from clinical norms (AAOS joint-motion tables and similar). They are not measured on EFT. Hinge flexion is from a straight limb; hip and shoulder flexion and abduction are from a limb hanging straight down; trunk and neck angles are from the bind pose, which is upright.

| joint | motion | table | reach in the fixture |
|---|---|---|---|
| Spine2 on pelvis | flexion / lateral bend / axial | -20 to 45 / ±20 / ±12 | -20 to 45 / ±20 / ±13 |
| Spine3 on Spine2 | flexion / lateral bend / axial | -20 to 40 / ±20 / ±30 | -21 to 40 / ±21 / ±30 |
| head on Spine3 | flexion / lateral bend / axial | -55 to 50 / ±40 / ±70 | -55 to 50 / ±40 / ±70 |
| shoulder | flexion / abduction / axial (int, ext) | -45 to 160 / -30 to 150 / 70, 80 | -46 to 160 / -30 to 148 / 68, 83 |
| elbow | flexion | 0 to 145 | 0 to 145 |
| hip | flexion / abduction / axial (int, ext) | -20 to 115 / -25 to 45 / 40, 45 | -20 to 117 / -24 to 47 / 39, 44 |
| knee | flexion | -2 to 140 | -3 to 140 |

"Reach" is where the production descriptor first violates its limit by more than 0.5° as each motion is swept from anatomical zero with the parent at bind. The fixture builds the motions from its own anatomy (EFT's hinge axes, measured bind flexion, bone directions), independently of the table's frames. Hinge and hip/shoulder reach ignore twist, since the axial rotation a limb arrives with depends on its path. The fixture fails when any motion except the hanging limb's axial rotation misses its range by more than 3°.

How each kind is built:

- **Trunk and neck.** Twist is flexion about the model's right axis, centred on the middle of the range. Swing Y is axial rotation and swing Z is lateral bend.
- **Knee and elbow.** Twist is flexion about EFT's authored hinge axis, oriented so positive flexes; the bind pose is already bent (knee 32°, elbow 37°). Swing allows 4° of side play in both directions, so the solver never fights a locked axis.
- **Hip and shoulder.** Twist is axial rotation about the limb. Swing is an elliptical cone about a centre direction. An ellipse rounds the reach between its axes, so the centre and half-angles are fitted to the pure-plane reach rather than taken as midpoints:

  | joint | centre flexion | centre abduction | half-angles |
  |---|---|---|---|
  | shoulder | 40.5° | 57° | 100.5° × 82° |
  | hip | 47° | 15° | 69° × 41° |

The shoulder has no clavicle or scapula body, so its cone covers the whole shoulder girdle.

## Neutral posture

The tone pulls toward NASA-STD-3000's neutral body posture, the relaxed posture of a body in microgravity:

| joint | neutral |
|---|---|
| neck (head on Spine3) | 24° flexion |
| Spine2, Spine3 | 5° flexion each |
| shoulder | 36° flexion, 49° abduction |
| elbow | 58° flexion (122° included angle) |
| hip | 52° flexion (128° trunk-thigh angle), 10° abduction |
| knee | 47° flexion (133° included angle) |

Axial rotations are neutral at the bind pose. Spine flexion and hip abduction are my reading of the standard's figure, not values it states. The fixture checks that every neutral pose lies inside its joint's limits.

## Results

Each configuration ran 12 scenarios: collapse, run-forward, headshot, chest-run, leg-shot, ledge, stairs, supine-drop, crouch-collapse, kneel, kneel-lean and kneel-fold. "Overshoot" is how far a joint goes past its own configured limits. "Slams" are limits reached at more than 3 rad/s.

Fold speed is the mean relative angular speed of all joints over the first 1.5 s, a measure of how loosely the body folds. Neutral is the mean final angle between each joint and its neutral posture. Asleep counts runs where every body was asleep within the 8 s run. Neck swings count reversals of the head's swing against the upper trunk faster than 1.5 rad/s.

| configuration | slams | worst overshoot ° | mean worst overshoot ° | worst anchor gap cm | mean worst anchor gap cm | fold speed rad/s | neutral ° | asleep | neck swings | targets met |
|---|---|---|---|---|---|---|---|---|---|---|
| Rupture before (EFT limits at the death pose, EFT mass scales, 3/1) | 179 | 7.0 | 4.9 | 10.0 | 6.7 | 1.52 | 39 | 3/12 | 27 | 86/132 |
| EFT limits, mass scales 1, 8/2 | 159 | 10.8 | 6.0 | 5.1 | 3.1 | 1.39 | 44 | 1/12 | 26 | 91/132 |
| anatomy limits, no tone, 8/2 (first raid build) | 50 | 6.9 | 4.3 | 4.4 | 3.1 | 1.74 | 50 | 0/12 | 22 | 104/132 |
| tone 4 → 22 rad/s from 60 % (second raid build) | 6 | 1.7 | 0.7 | 3.3 | 2.2 | 1.25 | 25 | 11/12 | 18 | 116/132 |
| **tone 2 → 32 rad/s from 75 % (third raid build)** | **2** | **2.6** | **0.7** | **3.8** | **2.2** | **1.49** | **32** | **9/12** | **18** | **110/132** |
| tone 3 → 32 rad/s from 75 % | 5 | 1.3 | 0.6 | 3.5 | 2.2 | 1.36 | 29 | 7/12 | 19 | 111/132 |
| tone 1 → 32 rad/s from 75 % | 7 | 3.7 | 1.0 | 4.8 | 2.5 | 1.66 | 34 | 4/12 | 27 | 107/132 |
| tone 2 → 32 rad/s from 75 %, damping ratio 0.4 | 14 | 2.3 | 1.0 | 4.4 | 2.5 | 1.87 | 30 | 3/12 | 25 | 104/132 |
| neutral pull 2 rad/s only | 22 | 3.8 | 1.5 | 4.2 | 2.7 | 1.39 | 34 | 10/12 | 19 | 105/132 |
| end-feel 32 rad/s only | 16 | 5.3 | 1.6 | 4.3 | 2.6 | 1.94 | 41 | 0/12 | 30 | 105/132 |

- **Limits alone** cut limit slams by about three quarters and let knees and elbows straighten, but the body folds faster than EFT's. In a raid that looked boneless and collapsed too fast.
- **Tone** brings folding back below EFT's speed and nearly removes slams and overshoot, because joints slow down before they reach a limit. Neutral pull mainly slows the fold; end-feel mainly stops the slams. Either alone does neither well.
- **Mass scales 1 and 8/2 iterations** halve the impact anchor gaps, with or without the anatomy table. Iteration sweep with hard stops and no tone, mean worst anchor gap per run: 3/1 6.2 cm, 6/2 3.9 cm, 8/2 3.3 cm, 12/3 2.7 cm.
- **Targets still missed by the third raid build:** anchor gaps of 2 to 4 cm during impacts (target 2 cm), and sleep later than 4 s or not within the run.

Tone is configurable under **Ragdolls | Joint Tone** (neutral pose pull, end-feel stiffness, end-feel onset, damping ratio). The values are host synchronized and apply to new corpses; defaults are `JointTone`'s constants.

## Propped corpses

The second raid build (4 → 22 rad/s from 60 %) left many head-shot corpses kneeling or slumped forward on their knees. Rupture's corpses in that raid went dormant 2 to 4.6 s after death (PhysX sleep), several with a largest pose change of only 1.0 to 1.1 m, against 1.8 m for corpses that lay down.

The fixture's standing-deaths sweep reproduces it: 64 seeded standing deaths (hips -5 to 35°, knees up to 45° extra flexion, trunk -5 to 25°, arms raised 0 to 60°, drift up to 1 m/s, 3 to 10 N·s to the head or chest). Propped means the pelvis body is above 25 cm (lying is 9 to 15 cm) at 5 s, when the default Ragdoll Sleep Time freezes a moving corpse. Head wobble counts head swing reversals above 0.5 rad/s while the pelvis is slower than 0.15 m/s and the body is awake.

| configuration | propped at 5 s | propped and asleep by 5 s | head wobble | fold speed rad/s | asleep by 5 s |
|---|---|---|---|---|---|
| no tone | 0/64 | 0 | 56 | 1.95 | 0/64 |
| tone 4 → 22 rad/s from 60 % | 5/64 | 3 | 22 | 1.42 | 37/64 |
| tone 3 → 32 rad/s from 75 % | 4/64 | 0 | 34 | 1.53 | 18/64 |
| **tone 2 → 32 rad/s from 75 % (third raid build)** | **1/64** | **0** | **34** | **1.66** | **6/64** |
| tone 1 → 32 rad/s from 75 % | 1/64 | 0 | 54 | 1.84 | 1/64 |
| tone 2 → 32 rad/s from 75 %, damping ratio 0.4 | 0/64 | 0 | 56 | 2.02 | 0/64 |

- **Propped corpses are friction arches.** Knees and the face or arms rest on the ground and the pelvis is held between them, with knees at their 47° neutral flexion and hips at 50 to 75°. Without tone every joint gives and the arch collapses. A neutral pull of 3 rad/s or more holds it, and the drive damping slows what movement is left below PhysX's sleep threshold, so the corpse sleeps up on its knees.
- **A stiffer end-feel that starts earlier also props:** in a grid of pull 1 to 3 rad/s, damping 0.4 or 1, end-feel 22 or 32 rad/s and onset 0.6 or 0.75, 2 → 32 rad/s from 60 % propped 6/32, from 75 % 0/32. The late onset keeps joints that rest in the outer mid-range off the steep part of the ramp.
- **The third raid build keeps slams low and props none asleep.** The one corpse up at 5 s is still moving and lies down by 8 s. The price is a faster fold than the second raid build (1.66 against 1.42 rad/s in the sweep), still below no tone (1.95).
- **Head wobble is not worse with tone** in the fixture: every toned configuration wobbles less than no tone. The strong head oscillation seen in the second raid build is not reproduced here.

## Dying phase and fading pull

Measured 2026-12-21 on HEAD `f77f05b` plus the uncommitted change, native bridge sha256 `9963f3efc74a…`. In raid, the 2 → 32 rad/s tone made corpses twitch and jiggle, a constant 5 → 32 rad/s from 50 % pull propped head-shot corpses on their knees, and bodies from a weapon-ready stance still collapsed at once. Two changes answer that:

- **Dying phase.** The death-pose resistance drive is now sized to carry a standing body (150 Nm at knees, hips and lower spine at strength 1) and releases joint by joint: knees after about 55 % of Dying Hold Duration (0.6 s), hips 70 %, trunk 85 %, neck and arms at the end, varied ±25 % per death and ±15 % per joint from the profile ID. Head and neck hits keep 60 % of the duration. Each drive fades with a half-cosine, so it holds near full strength first. The old quadratic fade weakened from the first substep and the old 2 to 8 Nm limits held nothing.
- **Fading pull.** The neutral pull eases out over Neutral Pull Fade seconds (half-cosine). Only the stiffness fades: with the damping faded too, corpses never fell asleep in the fixture (rest jitter 0.05 to 0.1 rad/s, like no tone at all).

The fixture's sweep is now 64 deaths around a weapon-ready stance: left foot forward (hip 5 to 35°, other hip -5 to 20°), stance width -4 to 8° per leg, knees 5 to 45°, trunk 0 to 25°, upper arms 25 to 75° forward, elbows 50 to 120°, trigger arm out 0 to 40°, drift up to 1 m/s, 3 to 10 N·s to the head or chest, 70 % from the front. Knees knock when the two knee joints come closer than 18 cm (the calves touch at 17 cm). Half-collapse is the mean time until the pelvis has dropped halfway to lying height. Variety is the mean standard deviation of the final joint angles across the 64 deaths. TGS 8/2 unless noted.

| configuration | propped at 5 s | propped and asleep | neck swings | head wobble | fold speed rad/s | knees knock | half-collapse s | variety ° |
|---|---|---|---|---|---|---|---|---|
| EFT values (Rupture before the anatomy table), PGS 3/1 | 0/64 | 0 | 170 | 60 | 1.74 | 5/64 | 0.25 | 24 |
| limits only, no tone | 1/64 | 0 | 124 | 68 | 2.43 | 0/64 | 0.27 | 29 |
| tone 2 → 32 from 75 %, constant | 3/64 | 0 | 182 | 37 | 1.92 | 1/64 | 0.28 | 16 |
| tone 5 → 32 from 50 %, damping 1.5, constant | 8/64 | 3 | 120 | 20 | 1.16 | 0/64 | 0.34 | 9 |
| defaults without the handover to tone (1.8.0 test build `ce06137dc8f0`) | 1/64 | 0 | 150 | 16 | 1.52 | 0/64 | 0.33 | 17 |
| default tone (4 → 32 from 60 %, damping 1.25, fading over 2 s), no dying phase | 2/64 | 0 | 156 | 18 | 1.34 | 0/64 | 0.31 | 17 |
| **defaults: tone and dying phase** | **2/64** | **0** | **132** | **11** | **1.41** | **0/64** | **0.34** | **18** |
| defaults on PGS | 3/64 | 0 | 103 | 26 | 1.32 | 0/64 | 0.33 | 18 |
| dying phase over 0.9 s | 3/64 | 0 | 134 | 15 | 1.44 | 0/64 | 0.35 | 18 |
| dying phase at 1.5x | 4/64 | 0 | 137 | 21 | 1.35 | 0/64 | 0.37 | 18 |
| dying phase with tone 5 → 32 from 50 %, damping 1.5, fading over 2 s | 8/64 | 1 | 106 | 8 | 1.20 | 0/64 | 0.35 | 17 |

- **Handover to tone** (2026-12-22, native bridge sha256 `3c824d5cc015…`). While a hold owned a joint its tone was off, and PhysX has one drive target per joint, so the two can't be summed. The last part of each fade therefore left the joint nearly limp: with the dying phase, bodies folded faster than with tone alone (1.52 against 1.34 rad/s). A hold now hands over once it falls below 20 % strength, roughly where the tone's damping torque matches it. That lowers fold speed by 6 to 11 % and mean overshoot by about a third or more in all four dying-phase variants. Thresholds from 10 to 70 % were tried: fold speed keeps falling slightly, while propping (2 to 5/64) and head wobble (11 to 25) scatter without a trend, so differences of that size in the table above are noise.

The remaining points were measured without the handover.

- **The dying phase delays the collapse only a little** at default strength (half-collapse 0.33 s against 0.31 s with tone alone and 0.27 s with no tone). A stronger or longer hold slows it more (strength 2 over 1 s: 0.45 s), but every hold that keeps the body up longer leaves more corpses kneeling, because the knees fold under a trunk that is still upright.
- **Legs first props least.** Releasing all joints together (90 % of the duration each) propped 3/64 with the default tone against 1/64 for the legs-first schedule.
- **An early end-feel props.** With the dying phase and a pull fading over 2 s, onset 50 % propped 5 to 6/64 and onset 60 % 1/64: an early end-feel holds deeply flexed knees stiff enough to carry a kneeling body. Fading the pull alone doesn't change that (5 → 32 from 50 %: 8/64 constant and 8/64 fading over 4 s).
- **Knee knocking does not reproduce** in the fixture: no configuration with tone brings the knee joints within 18 cm in more than one of 64 deaths. The in-raid inward collapse probably depends on the animated death pose, which the fixture does not have.
- **Variety:** strong constant pull pulls final poses together (9° against 16 to 18° for the defaults); no tone varies most (29°) because limbs end on their limits.

## TGS solver

Measured with the third raid build's tone (2 → 32 rad/s from 75 %), before the dying phase; the current defaults on both solvers are in the table above. Same 12 scenarios, anatomy limits unless noted. Step is the mean wall time of one scene step over the first 1.5 s, one rig, single-threaded.

| configuration | slams | worst overshoot ° | mean worst overshoot ° | worst anchor gap cm | mean worst anchor gap cm | fold speed rad/s | neutral ° | asleep | targets met | step ms |
|---|---|---|---|---|---|---|---|---|---|---|
| PGS 8/2 | 2 | 2.6 | 0.7 | 3.8 | 2.2 | 1.49 | 32 | 9/12 | 110/132 | 0.029 |
| TGS 8/2 | 13 | 3.1 | 0.9 | 2.8 | 1.0 | 1.51 | 30 | 11/12 | 111/132 | 0.038 |
| TGS 4/1 | 11 | 2.8 | 1.1 | 4.1 | 2.2 | 1.52 | 30 | 11/12 | 109/132 | 0.031 |
| TGS 8/2, EFT joint values and mass scales | 234 | 10.7 | 7.5 | 3.6 | 1.7 | 1.64 | 41 | 3/12 | 93/132 | 0.031 |

- **TGS at 8/2 halves joint separation** (mean worst anchor gap 1.0 cm against 2.2 cm; the only configuration under the 2 cm target) for 30 to 40 % more step time. Fold speed, sleep and final poses barely change, and more limit hits get through.
- **TGS at 4/1** costs the same as PGS at 8/2 and gives up the separation gain.
- **TGS alone doesn't fix EFT's rig:** with EFT's limits and mass scales it slams more than PGS (234 against 179).
- **TGS costs more in crowded scenes.** In the native mixed benchmark (30 loose, unjointed corpses and 1,024 casings) TGS took 1.0 to 2.4 ms per step against 0.6 to 1.1 ms on PGS, 1.5 to 2.8 times as long, and more casings stayed awake. Casings alone cost about the same. The native bridge tests run on both solvers.
- TGS changes every actor in the scene (casings, weapons, gibs), which the rig doesn't cover. It is a local, next-raid setting (**Ragdolls | Physical Properties → PhysX Solver**), TGS by default after raid testing; PGS stays selectable.

## End-feel springs

PhysX D6 limits can be soft: a spring with damping that acts only past the limit. I tried them as clinical end-feels: critically damped springs at a fixed natural frequency, with stiffness scaled by an estimate of the inertia each joint moves (0.1 kg·m² for the head to 5 kg·m² for the lumbar spine). Measured across the same 8 scenarios:

| end-feel | iterations | slams | worst overshoot ° | mean worst overshoot ° |
|---|---|---|---|---|
| springs at 20 rad/s | 3/1 | 66 | 39.5 | 30.1 |
| springs at 20 rad/s | 8/2 | 79 | 99.7 | 39.3 |
| springs at 40 rad/s | 8/2 | 72 | 41.9 | 25.9 |
| springs at 40 rad/s | 16/4 | 68 | 43.8 | 26.1 |
| hard stops | 8/2 | 38 | 6.2 | 4.5 |

Impacts and body weight carry soft joints 25° to 45° past their range: knees hyperextend by 10° to 18°, and a knee went 38° past its limits when its side play was sprung too. Hard stops also slam less, because a spring past a limit lets joints build speed before it resists. Progressive resistance therefore comes from the tone drives inside the range, which stiffen toward the limits, not from softer limits.
