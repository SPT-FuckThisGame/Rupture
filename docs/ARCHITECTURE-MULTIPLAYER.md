# Multiplayer and authority

Core owns injury policy consumers, procedural rendering and corpse state. The optional Fika assembly owns integration with Fika's player roles, manager lifecycle and packet transport. A graphical peer constructs its own meshes from authoritative descriptors and its local equipped assets; health remains native EFT/Fika state.

## Runtime selection

[IMultiplayerRuntime](../src/Rupture/Multiplayer/IMultiplayerRuntime.cs) defines role/identity queries, lifecycle, impact/death routing, blood requests and descriptor sends. [StandaloneRuntime](../src/Rupture/Multiplayer/StandaloneRuntime.cs) supplies no-op networking and local reset behavior. Its network-role flags, including `IsNetworkAuthority`, are false. Core solo policy therefore uses the appropriate `!IsRemoteClient` path; do not equate “not a server” with “must wait for an authority.”

[MultiplayerRuntime](../src/Rupture/Multiplayer/MultiplayerRuntime.cs) checks the BepInEx chainloader for `com.fika.core`. Without Fika it never loads the Fika-dependent assembly. With Fika it loads adjacent `Rupture.Fika.dll`, verifies assembly version against core, constructs `Rupture.Fika.FikaRuntime`, assigns the current runtime before initialization and initializes it. Failure disposes partial state, restores the standalone object and propagates the error; plugin startup then disables Rupture. The restore is cleanup, not permission to continue a Fika raid with solo decisions.

[FikaRuntime](../src/Rupture.Fika/FikaRuntime.cs) implements the contract and subscribes to network-manager creation/destruction. Authority means server or headless. A client-only process is a remote client while its authority is Pending or Compatible, and a local-only client once that authority is Incompatible (below). Headless detection uses Fika's backend utility. Adapter packet wrappers translate core data into Fika serialization types; core does not reference `Fika.Core`.

A local-only client (`IsLocalOnlyClient`) is a client whose authority is Incompatible for the current network session. Its `IsRemoteClient` and `IsNetworkAuthority` are false, as in solo, so core uses its solo cosmetic presentation: its own corpses, wounds and blood under local configuration. It never takes ownership of shared state: other players' health and effects, inventory operations such as headgear throws, AI and bot state, or living bot leg-sever ownership and stump damage. It sends no Rupture traffic. Compatibility is resolved when the authority's hello arrives, normally within one round trip. The result is latched for the session; if no compatible hello arrives, the peer becomes local-only at the 10-second handshake deadline. Core reads the flags live, so a pending remote client can become local-only. Manager destruction resets the state to the default.

## Authority matrix

| Action | Origin / decision owner | Receiver behavior |
| --- | --- | --- |
| Native living damage | Existing Fika damage route | Fika applies its own damage packet; Rupture only sets the impact context of the hit around it. |
| Death limb totals | Victim owner for a remote human | Authority validates identity, waits for death/controller state, imports totals and evaluates outcome. |
| Corpse hit intent | Hitting peer with captured sample/target | Authority resolves lifetime and admits the impact; local prediction can respond immediately. |
| Limb sever / head wound | Authority policy (or solo locally) | Graphical peers generate local geometry; headless records required logical state. |
| Living bot leg sever / treatment / fall | Solo instance or Fika authority | Clients present injury, phase and pose state without applying stump health damage; current prone state is refreshed periodically. |
| Living blood request | Owner of the bleeding player | Host checks peer/profile and active native effect, assigns normalized stream descriptor; all peers consume start/stop. |
| Corpse forces, start, wake and settle | Authority | Clients deduplicate/predict or apply lifecycle/motion state. Each ragdoll packet carries an `OwnershipEpoch` stamped by the authority on handoff adoption; clients drop lower epochs and retain state for held corpses ([CORPSE-HANDOFF-API.md](CORPSE-HANDOFF-API.md)). |
| Live corpse pose | Authority completed external step | Client assembles complete body sets and performs kinematic playback. |
| Fracture appearance | Each graphical peer from native replicated fracture effects | Deterministic local additive geometry; no Rupture fracture packet. |
| Procedural gib motion, particles, clothing paint | Local graphical simulation | No gib trajectory, vertex buffer, parcel or paint texture replication. |

## Handshake, protocol and configuration

[FikaImpactNetwork](../src/Rupture.Fika/Impacts/FikaImpactNetwork.cs) defines **protocol 21** and the exact release string from `PluginInfo.Version`. Protocol 16 added `OwnershipEpoch` to the seven corpse ragdoll packets (force, point impulse, pose snapshot, radial impulse, settle, start, wake). Protocol 17 changed the handshake: on connect, each side sends a reliable raw message carrying an EPacketType value that Fika does not define, which vanilla Fika ignores. The server direction is prefixed with Fika's relay byte 0. Protocol 18 adds the reliable joint-reference packet (see Motion, prediction and settle). Protocol 19 marks the move of every role to the same fixed 60 Hz physics step; its wire layout is unchanged, but a 30 Hz peer would simulate corpses differently. Protocol 20 removes the joint-reference packet: joints come from the bind-fixed anatomy table on every peer, and the configuration snapshot appends the four joint tone settings, the two dying-phase settings and the neutral pull fade. Each network session uses a 32-character GUID session string. Each peer starts Pending and resolves to Compatible or Incompatible, latched for that connection. A matching protocol and release make the peer Compatible. A mismatched or older protocol or release, or an invalid hello, makes it Incompatible. A peer still Pending after 10 seconds becomes Incompatible. No handshake outcome disconnects a peer: Incompatible peers receive no Rupture traffic and the session continues. Session checks remain part of hello validation; a failed check makes the peer Incompatible. This wire check is separate from adapter assembly-version and native ABI checks. The current hello includes a headless requester declaration and the configuration snapshot; living bot injuries use their own bounded packets. The damage envelope embeds the separate victim network ID followed by Fika's readonly `DamagePacket` serialization. The [frozen fixture guide](../tests/Rupture.RegressionTests/Fixtures/README.md) distinguishes historical payload coverage from current protocol tests. Protocol 21 replaces the damage envelope with the hit context described under [Living damage](#living-damage-and-deferred-death) and drops the pre-1.5.4 hello.

The authority's configuration snapshot has a positive revision and exactly twenty-six validated serialized values, in this order:

1. `EnableDismemberment`
2. `EnableBloodEffects`
3. `KillshotStreamDuration`
4. `DismembermentStreamDuration`
5. `MaxDecals`
6. `ShotIntensity`
7. `GrenadeExplIntensity`
8. `RagdollSleepTime`
9. `LocalizedRagdollPhysics`
10. `WakeCorpsesOnImpact`
11. `DismembermentMomentumThreshold`
12. `AutomaticHeadgearDetachment`
13. `LivingBotLegSevering`
14. `LivingLegMomentumThreshold`
15. `LivingLegSeveringSpecialAI`
16. `LivingLegSeveringExplosionsOnly`
17. `CorrectedLethalImpulse`
18. `InheritRootVelocity`
19. `AngularResistance`
20. `NeutralPosePull`
21. `EndFeelStiffness`
22. `EndFeelOnset`
23. `ToneDamping`
24. `DyingHoldStrength`
25. `DyingHoldSeconds`
26. `NeutralPullFade`

[RuptureConfiguration](../src/Rupture/RuptureConfiguration.cs) parses and validates the whole snapshot before assigning anything. Nonfinite numeric values, invalid ranges, length/type errors and malformed snapshots cannot partially override a client. Revisions order subsequent authority updates. Local preferences are saved separately from in-memory overrides and restored on network reset. Casing settings, debug settings, geometry scheduling budget, external environment mode, dispatcher threads and the PhysX solver remain machine-local.

Graphical hosts use their own settings. A headless authority normally adopts the first valid requester's complete snapshot from a Compatible peer before raid start, then broadcasts it to clients and later joiners. The requester declares `IsHeadlessRequester`, sends revision zero and a 32-character session ID, and supplies its local preferences before incoming authority values replace them. This declaration is trusted; it is not independently authenticated as the matchmaking requester. Later declarations cannot replace an adopted snapshot, and reconnects do not become requesters. Ordinary clients cannot supply authority configuration.

Headless raid-start requests wait for configuration adoption and successful broadcast, or for the 10-second handshake deadline when no compatible requester has arrived. In that case headless uses its own settings for the raid and releases start after the deadline. **Force Headless Configuration** selects headless-local settings instead, ignores requester payloads without rejecting the declaration, and waits only for broadcast. The toggle is local, defaults to disabled and is sampled for the next raid. Temporary adopted values are protected from configuration-file persistence. Network-manager reset restores local preferences and clears requester/start-gating state.

Important boundary: Rupture sends are filtered per peer. Impact-network packets, descriptor sends and the `FikaRuntime` wrappers (`Send*`, `SendDeath`, `SendCorpse`, `DeferCorpse`, `RequestBloodStream`) address only Compatible peers, and a local-only client sends nothing. Receive-side validation remains per packet type: the impact network verifies session, sequence and sender association, while ordinary descriptors rely on their registered server/client direction and core admission validation. Do not describe the handshake as a wrapper around every receive call.

## Living damage and deferred death

[FikaImpactHooks](../src/Rupture.Fika/Impacts/FikaImpactHooks.cs) leaves Fika's damage packet alone. Fika builds a `DamagePacket` only to send it at once, so a prefix on its constructor sends a `DamageContextPacket` first, on the same reliable ordered channel. It carries the session, a nonzero sequence, the victim's network ID, the exact hit point and the captured impact sample. Only bullets and grenade fragments with a valid sample or launch origin get one.

A client sends contexts only to a Compatible host. The host forwards a context to the Compatible peer that owns the victim, or keeps it when the victim is a bot or its own player. Peers without Rupture receive only Fika's packet.

The owner keeps up to 128 contexts for five seconds. A hook around `FikaPlayer.HandleDamagePacket` takes the one with the same victim and the same hit point, sets `ImpactStateService.Current` for the call and restores it in a finalizer. A hit without a context is applied with an empty one: the damage is always Fika's.

Victim-owner death snapshots already include the lethal sample in accumulated limb totals. The host validates totals, owner profile and player ID and can wait for local native death/controller readiness. Importing totals and remembering the lethal sample must not add that sample again. The authority then invokes the ordinary death policy path. Lifecycle-only native death callbacks are deferred so they cannot preempt a still-running lethal applied-damage postfix.

## Living bot injury state

[BotSeverStateService](../src/Rupture/Health/BotSeverStateService.cs) owns living anatomy, reservations, stump health loss and treatment on the solo instance or Fika authority. [BotSeverPacket](../src/Rupture.Fika/Impacts/BotSeverPacket.cs) carries reliable injury/treatment/phase changes, falling poses at up to 20 Hz and periodic reliable prone state. Clients bind profile/network identity to the server session, reject invalid or stale state, and present the result without ticking stump damage. A bounded five-second queue handles delayed observed-player creation; periodic state permits retrying missing local geometry. This refresh is specific to living severed bots, not a general injury-history replay service.

Death cancels pending living cuts and releases temporary living physics before corpse construction. Committed missing anatomy survives that transition. The [living severing guide](Living-Bot-Leg-Severing.md) describes health, surgery, topology and live acceptance requirements. The [corpse control API V1](CORPSE-CONTROL-API.md) remains restricted to actual corpses and must not be used for living or Fika-downed ragdolls. Consumers transport their own interaction claims to the authority; Rupture continues to own the sole corpse pose stream.

## Headgear and corpse inventory

Automatic Headgear Detachment defaults to enabled and uses the existing host visual configuration snapshot. Disabling it stops new Rupture throws; an already submitted EFT operation is allowed to finish. Head wounds and other effects keep their existing settings.

Each corpse still throws headwear, earpiece, face cover and eyewear in order, at most one new operation per update. Advancement requires local slot removal, a successful terminal operation callback, and creation of world loot with the same item instance. A missing callback or world object stops the sequence at the existing one-second deadline; no retries, extra delays, forced item moves or inventory repairs are performed. Local completion does not acknowledge remote clients.

The core wraps the callback on EFT AbstractOperation.Execute directly, before Fika's pooled callback handler. The original callback and exceptions retain their normal behavior. A controller callback also records simulation rejection before an operation exists. Equipment/controller bindings resolve current inventory on access. Before starting a throw, the exact item and slot address must still agree. Fika owners must remain registered under the same NetId and have an authoritative sender; observed human owners and retired network actors are skipped with a diagnostic instead of initiating an unsynchronized throw. This does not implement an owner-client request protocol for remote humans.

The optional Fika adapter observes incoming tracked throws/moves, operation conversion, pickup rejection and inventory replacement. It does not modify those packets or their results. Missing player registration is captured when the item's ID is already in the local history. World-loot creation is observed on both host and clients. A replacement snapshot that equips an item previously observed as world loot is reported.

The adapter also aligns an observed controller's lookup root with its replacement equipment. In the EFT 1.3.5 baseline, `InventoryController.ReplaceInventory` replaces `Inventory.Equipment` but leaves `ItemController.RootItem` unchanged. `GameWorld.FindItemWithWorldData` searches registered owners through `TryFindItem`, which still traverses that root. This can resolve the pre-corpse item copy while corpse slots contain the replacement copy with the same ID. The fix runs immediately after inventory replacement, only for `ObservedInventoryController`, only when both roots are equipment with the same nonempty ID, and only when their references differ. It changes the root alias only: native corpse creation and inventory operations retain responsibility for addresses, slots and world registration. Hosts, standalone controllers and different inventory IDs are not changed. Successful repairs enter the bounded journal as `lookup-root synchronized=True`; guarded mismatches report a warning. This is independent of the detachment toggle because a stale registered owner also affects normal item lookup.

The adapter observes `FikaClient.HandleInventoryPacket(in InventoryPacket, FikaPlayer)` with a readonly prefix before stock execution. It does not hook the removed `OnInventoryPacketReceived` method or alter stock inventory packet results. No automated check covers the root replacement, because it needs live game objects. Diagnostic bounds and reproduction requirements are in the [runtime checklist](RPT-Ragdoll-Runtime-Inspection.md#headgear-detachment-and-pickup).

## Corpses on a Fika client

EFT 1.3.5 stops the physics of an `ObservedCorpse` in `OnRagdollCreated` and then plays back the 30 Hz positions that Fika's host streams. [ObservedCorpseHooks](../src/Rupture.Fika/Ragdolls/ObservedCorpseHooks.cs) skips that stop and drops Fika's `CorpsePositionPacket` for the corpses Rupture drives, so only one source moves them. Fika keeps corpses of players who were already dead when the client joined, and all corpses while Rupture's physics is unavailable. The host still sends Fika's stream, which is how clients without Rupture see the motion that Rupture simulates.

## Corpse identity, queues and admission

`CorpseInteractionTarget` binds captured intent to the corpse and its impact lifetime, not just a reusable network ID. Head impacts retain point and direction in head-local space before transport. Pending corpse intents are bounded to 128 with a ten-second deadline. A deferred intent receives its outgoing sequence when it is actually sent, avoiding stale sequence allocation while identity is unresolved. The processing result distinguishes applied, stale, waiting-for-identity, waiting-for-death-data and rejected.

[CorpseInteractionTarget](../src/Rupture/Ragdolls/Classes/CorpseInteractionTarget.cs) is the retained identity/anatomy value shared by impact and geometry paths. [BodyHierarchyPath](../src/Rupture/Ragdolls/Classes/BodyHierarchyPath.cs) supplies identical relative body names to the coordinator and external rig bindings, including `.` for the root and null for a transform outside that hierarchy.

[RagdollCoordinator](../src/Rupture/Ragdolls/Classes/RagdollCoordinator.cs) keys state by profile/player/death sequence and maintains event deduplication and terminal tombstones. Head events permit order-independent admission. Pending head/limb reconstruction expires after ten seconds. [EventAdmission](../src/Rupture/EventAdmission.cs) records successful admission rather than marking an event consumed before its local binding can succeed.

A provisional native death sequence can be replaced by the authority identity for the same player without erasing the impact lifetime/totals needed to process already captured work. Real corpse retirement invalidates that lifetime so old requests cannot target a later corpse. An observer geometry failure/expiry logs and preserves its intact limb collider; it does not turn failed rendering into a phantom missing hit target.

## Motion, prediction and settle

Lifecycle/force/destruction descriptors use reliable ordered transport by default. Live pose snapshots use unreliable transport and are published from completed external steps at up to 30 Hz, plus a committed bootstrap snapshot. Each carries snapshot sequence, authority simulation time, represented delta, chunk metadata and body state.

The current snapshot limit is 64 bodies and fourteen poses per unreliable chunk. The complete core fits one chunk; independent bodies use additional chunks. Core bodies and independent weapons are included. Generic registered detached motion can be eligible, but local procedural limb gibs explicitly opt out of both live and settle capture.

Clients validate and assemble out-of-order chunks before exposing any frame. Incomplete assemblies are discarded by update-cycle expiry; duplicate, inconsistent, stale or oversized sets do not partially move a corpse. A complete, locally bindable snapshot need not wait for reliable start metadata that arrives later.

[PendingPoseSnapshotAssembly](../src/Rupture/Ragdolls/Classes/PendingPoseSnapshotAssembly.cs) owns the chunk slots, matching timing/count metadata and complete-array construction for one snapshot. The coordinator owns corpse admission, sequence barriers, discard counters, update-cycle expiry and playback publication. Duplicate chunks leave the earlier slots intact; inconsistent metadata or a complete count mismatch discards the assembly.

Initially the client predicts with local dynamics. Complete authority sets are buffered (at most 64, about 2 s at the publish rate) and played back on a per-corpse playout clock ([AuthorityPlaybackClock](../src/Rupture/Ragdolls/Classes/AuthorityPlaybackClock.cs)). Over the last second it tracks the least-delayed arrival offset, the arrival jitter above it and the largest frame spacing. Playback aims that spacing plus the jitter plus 10 ms behind the least-delayed arrival, clamped to 50-250 ms. It steers toward that target by at most ±15% playback rate and only jumps forward when it trails by more than 0.3 s; it never jumps backward. Prediction keeps running until the target reaches the oldest buffered set, then playback atomically takes kinematic ownership. The first takeover of a death starts at the oldest buffered set even when the target is already past it (the corpse activated late on this client), at most 2 s behind, and closes the gap at up to 30% faster than real time without jumping; later takeovers start at the target. The per-body difference between the visible prediction and the sampled authority pose fades out over 0.25 s (smoothstep) on top of the moving stream; a core-body difference above 1.5 m snaps instead. A forward clock jump fades from the last presented pose the same way. Positions follow a cubic Hermite curve through the sampled velocities, falling back to the chord at an end whose velocity opposes or far exceeds it (a contact inside the interval); rotations slerp. A late frame is bridged by up to 50 ms of velocity extrapolation, never past a terminal frame. It is full-state playback; the fading offset is presentation only and never feeds velocity back into prediction. The next step applies pending authority state after completing prior local simulation and before submitting again.

A locally originated new impact immediately begins a prediction epoch and raises a snapshot-sequence barrier. Further hits before the authority takes over again extend the same epoch without moving the barrier, so a burst does not keep the client predicting alone until it ends. Echo records with a bounded lifetime prevent double application when the authority event returns. A point impulse matches by its impulse vector (bullet direction and momentum, within 10%) on the same kind of body, core or weapon, oldest first: the authority replays the shot against its own pose, so the same bullet often lands on another body or point. Radial and force echoes match their origin, force and parameters. A newer complete authority state can then resume playback. The prediction leads the authority stream by the round trip plus the playout delay, so playback after a prediction does not join at the start of the authority's reaction, which would show the reaction a second time: the client keeps its own reaction until the playout target is 0.5 s into the authority's (`PredictionHandoverSeconds`), joins there and skips the frames before it (`skippedAtTakeover`); the remaining difference fades out like any takeover error. The independent weapon can enter prediction without unnecessarily reactivating the entire corpse core.

Before protocol 19 the headless simulated corpses in 25-33 ms steps and a graphical client once per frame, a few milliseconds. A corpse at rest is a balance between its joints and its contacts found at the authority's step size, and it keeps error that coarse steps tolerate: anchor gaps of tens of millimetres, joint overshoot held by floor contact, shallow penetration. When a client predicts a hit on such a corpse, its finer steps correct that error at roughly the error over the step time, several times faster than the authority does; joint corrections have no speed cap in PhysX, so limbs are thrown, mostly upward, until playback pulls them back. No correction of the starting pose fixes this: moving the joint error into the limits pushes the limbs into the floor instead. Only matching step sizes or not predicting removes it. Since protocol 19 every role steps in the same fixed 1/60 s steps (see [physics cadence](ARCHITECTURE-PHYSX.md#frame-cadence-and-pose-synchronization)), which removes the mismatch; Fika raids confirmed it, and prediction is on by default again. **Enable Corpse Prediction** (Multiplayer, local, default on) chooses: off, a client applies neither its own nor the authority's corpse impacts locally, and a network wake activates the corpse kinematic in its settled pose until playback takes over, so every reaction after the death fall is the authority's and arrives after the playout delay. The death fall itself is still predicted. The independent weapon, when it lies within 1.5 m of the core, becomes dynamic with a predicted core: the authority simulates the two together, and a kinematic weapon under a predicted leg would be an immovable block.

Joint frames and limits come from the anatomy table (`HumanJointAnatomy`), which fixes them to the authored bind pose, not to the pose a body died in. Every machine therefore builds identical joints for the same death without exchanging anything, and a rebuild after a corpse handoff gets the same joints again. Protocols 18 and 19 instead centred limits on each rig's capture pose and had the authority send its capture rotations in a reliable joint-reference packet; protocol 20 removes that packet.

A severed limb's core bodies are parked on their anchor without joints or collision, so on the authority they can pass through the floor as the torso moves. Every live and terminal pose marks such a body with `RagdollPose.SeveredFlag`. A client that still simulates a flagged body removes it the same way before applying the pose (logged as a warning): otherwise its next prediction would start with a jointed, colliding limb inside the floor and throw the corpse out of it. A sever that matches no physics body is also logged. The flag uses the former reserved pose byte, so the wire layout is unchanged.

Reliable settle carries an exact terminal state on the same authority timeline. Once playback reaches it, the represented bodies are parked at that exact state. Clients never choose terminal settle merely because their own sleep timer expired. Authority motion-epoch state and logs distinguish a reactivated corpse that is publishing new samples from a retained settled corpse with no active publication.

## Reset, reconnect and external assumptions

Raid reset clears pending impacts, effect state, coordinator identities/assemblies, predictions, corpse bindings and graphical work. Adapter `ResetRaid` is narrower than a complete network reset: peer/session/configuration state is reset on manager destruction/disposal. Network reset clears sequence/session bookkeeping, peer compatibility states, and restores local configuration overrides; disposal removes retained hooks/event subscriptions.

There is no general historical corpse/geometry replay store. Living severed-bot state is refreshed periodically, and authority configuration is sent to later joiners; these do not reconstruct other historical injuries. Reconnect creates a new network session and cannot authorize retained descriptors from an earlier raid/session. Retained corpse state during one raid exists for its live lifecycle and stale-event rejection.

Threading boundary: Fika registered receive callbacks call core handlers directly, including Unity-facing resolution; the adapter contains no general main-thread dispatch queue. Correct callback thread scheduling therefore depends on the installed Fika manager's execution contract. Repository source establishes this dependency, not the scheduling behavior of every external Fika build. Verify the matched runtime before changing transport callback threading.

Use protocol fixtures, source wiring tests and native motion tests for their specific contracts. Live graphical-host/headless-host runs remain necessary for owner damage ordering, delayed corpse identity, dropped/reordered pose chunks, prediction echoes, weapon independence and terminal alignment. Position synchronization alone does not prove identical locally reconstructed geometry or motion inputs.
