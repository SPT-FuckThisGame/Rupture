#if UNITY_EDITOR
// Executes the production living-fall partial in Unity, with fixture EFT actors and
// a local Unity physics scene standing in for the separately tested native backend.
using System;
using System.Collections.Generic;
using System.IO;
using EFT;
using EFT.AssetsManager;
using EFT.Interactive;
using Rupture.Dismemberment.Classes.Limbs;
using Rupture.Health;
using Rupture.Ragdolls.Classes;
using Rupture.Ragdolls.External;
using UnityEngine;
using UnityEngine.SceneManagement;

[UnityEditor.InitializeOnLoad]
public static class LiveSeverRuntimeTests
{
    static LiveSeverRuntimeTests()
    {
        UnityEditor.EditorApplication.playModeStateChanged += state =>
        {
            if (state != UnityEditor.PlayModeStateChange.EnteredPlayMode || !UnityEditor.SessionState.GetBool("LiveSeverTests", false)) return;
            UnityEditor.SessionState.SetBool("LiveSeverTests", false);
            try { Run(); UnityEditor.EditorApplication.Exit(0); }
            catch (Exception exception) { Debug.LogException(exception); UnityEditor.EditorApplication.Exit(1); }
        };
    }
    internal static int Checks;
    /// <summary>A one-segment gib on <paramref name="gib"/>'s rigidbody; the fixture runtime ignores the shape contents.</summary>
    internal static DetachedGibAssembly OneBodyGib(GameObject gib) => new DetachedGibAssembly
    {
        Segments = new[] { new DetachedGibSegment { Body = gib.GetComponent<Rigidbody>(), Shapes = new[] { new ExternalTransientConvexShape() } } }
    };
    internal static void Check(bool value, string label)
    { if (!value) throw new Exception(label); Checks++; Debug.Log("PASS: " + label); }
    public static void RunBatch()
    {
        UnityEditor.SessionState.SetBool("LiveSeverTests", true); UnityEditor.EditorApplication.EnterPlaymode();
    }
    private static void Run()
    {
        ShadowRagdollWorld.VerifyLivingLifecycle();
        File.WriteAllText(Path.Combine(Directory.GetParent(Application.dataPath).FullName, "verification.json"),
            "{\"passed\":true,\"checks\":" + Checks + "}");
    }
    internal static Player Actor()
    {
        var root = new GameObject("fixture bot"); var player = root.AddComponent<Player>();
        player.Transform = new TransformRef { Original = root.transform };
        player.PlayerBody = root.AddComponent<PlayerBody>();
        var skeleton = new GameObject("skeleton"); skeleton.transform.SetParent(root.transform, false);
        player.PlayerBody.SkeletonRootJoint = skeleton;
        var pool = root.AddComponent<PlayerPoolObject>();
        var spawners = new List<RigidbodySpawner>();
        var hitColliders = new List<BodyPartCollider>();
        // EFT's leg topology and body names: the anatomy table names every joint, and the foot is a bone inside the calf body.
        var pelvis = new GameObject("Base HumanPelvis"); pelvis.transform.SetParent(skeleton.transform, false);
        pelvis.transform.localPosition = new Vector3(0, 2, 0);
        pelvis.AddComponent<BoxCollider>().size = Vector3.one * .2f;
        var pelvisSpawner = pelvis.AddComponent<RigidbodySpawner>(); spawners.Add(pelvisSpawner);
        var joints = new List<CharacterJointSpawner>();
        for (int side = 0; side < 2; side++)
        {
            RigidbodySpawner parent = pelvisSpawner;
            foreach (string name in new[] { "Thigh1", "Calf" })
            {
                var bone = new GameObject((side == 0 ? "Base HumanL" : "Base HumanR") + name); bone.transform.SetParent(parent.transform, false);
                bone.transform.localPosition = new Vector3(name == "Thigh1" ? (side == 0 ? -.3f : .3f) : 0, -.4f, 0);
                bone.AddComponent<BoxCollider>().size = Vector3.one * .2f;
                var spawner = bone.AddComponent<RigidbodySpawner>(); spawners.Add(spawner);
                hitColliders.Add(new BodyPartCollider { Collider = bone.GetComponent<Collider>(),
                    BodyPartColliderType = name == "Thigh1" ? (side == 0 ? EBodyPartColliderType.LeftThigh : EBodyPartColliderType.RightThigh) :
                        (side == 0 ? EBodyPartColliderType.LeftCalf : EBodyPartColliderType.RightCalf) });
                var joint = bone.AddComponent<CharacterJointSpawner>(); joint.Connected = parent; joints.Add(joint);
                if (name == "Thigh1")
                {
                    var reference = new TransformRef { Original = bone.transform };
                    if (side == 0) player.PlayerBones.LeftThigh1 = reference; else player.PlayerBones.RightThigh1 = reference;
                }
                else
                {
                    var foot = new GameObject(side == 0 ? "Base HumanLFoot" : "Base HumanRFoot"); foot.transform.SetParent(bone.transform, false);
                    foot.transform.localPosition = new Vector3(0, -.4f, 0);
                }
                parent = spawner;
            }
        }
        pool.RigidbodySpawners = spawners.ToArray(); pool.JointSpawners = joints.ToArray();
        player.PlayerBones.Pelvis = new TransformRef { Original = spawners[0].transform };
        player.PlayerBones.BodyPartColliders = hitColliders.ToArray();
        return player;
    }
}

namespace Rupture.Ragdolls.Classes
{
    internal static partial class ShadowRagdollWorld
    {
        private static IExternalPhysicsRuntime _externalRuntime;
        private const string WeaponPath = "@weapon";
        private static readonly Dictionary<string, PendingColliderDisable> PendingColliderDisables = new Dictionary<string, PendingColliderDisable>();
        private static readonly HashSet<string> FailedColliderDisableProfiles = new HashSet<string>();
        private sealed class DetachedEffect { }
        // The fixture runtime has no prefetch extension: the production non-blocking route is unavailable, so every acquisition is synchronous.
        private enum EnvironmentWait { Ready, Pending, Synchronous }
        private enum EnvironmentAcquisition { Acquired, Pending, Failed }
        private struct EnvironmentWaitState { internal float StartedAt; internal Vector3 Center, SweepEnd; }
        private static long _environmentSyncFallbacks;
        private static EnvironmentWait PollEnvironment(uint consumerId, ref EnvironmentWaitState wait, Vector3 center, Vector3 sweepEnd,
            float now, out Vector3 boundCenter, out Vector3 boundSweepEnd)
        { boundCenter = center; boundSweepEnd = sweepEnd; return EnvironmentWait.Synchronous; }
        private static bool CorridorCovers(Vector3 center, Vector3 start, Vector3 end) => false;
        /// <summary>The fixture has no step clock; every body is drawn at its latest pose, as on the headless.</summary>
        internal static float PresentationAlpha => 1f;
        private static string GetCorpseName(CorpseRagdoll ragdoll) => "fixture corpse";
        private static bool TryBuildWeaponBox(Rigidbody body, IReadOnlyList<Collider> colliders, string profile, out ExternalBoxShape box, out string failure)
            => throw new NotSupportedException("weapon fitting is outside the living/corpse handoff fixture");
        private static uint _externalGroupSequence;
        private static int _localEnvironmentMask;
        private static bool EnsureScene(out string failure) { failure = null; return _externalRuntime != null; }
        private static int GetSupportCount(Rigidbody body) => PhysicsExtensions.UpdateController.Count(body);
        internal static void VerifyLivingLifecycle()
        {
            var runtime = new LivingFixtureRuntime(); _externalRuntime = runtime;
            Player player = LiveSeverRuntimeTests.Actor();
            var pool = player.GetComponent<PlayerPoolObject>();
            Vector3 bind = pool.RigidbodySpawners[0].transform.localPosition;
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.position = new Vector3(4, -.1f, 3); floor.transform.localScale = new Vector3(10, .2f, 10);
            _localEnvironmentMask = Physics.DefaultRaycastLayers; Physics.SyncTransforms();
            try
            {
                LiveSeverRuntimeTests.Check(BeginLivingFall(player, out _), "living fall admitted without death");
                LiveSeverRuntimeTests.Check(player.HealthController.IsAlive && !player._characterController.isEnabled &&
                    !player.BodyAnimatorCommon.enabled && !((Player.FirearmController)player.HandsController).Pressed,
                    "living fall freezes animation, movement and active fire");
                LiveSeverRuntimeTests.Check(runtime.Count == 5 && runtime.JointCount == 4 && PhysicsExtensions.UpdateController.Total == 0,
                    "only external bodies retain simulation ownership");
                var data = new BotSeverData(); CaptureLivingFall(player, ref data);
                LiveSeverRuntimeTests.Check(data.Phase == 1 && data.Remaining <= 1 && data.BonePaths.Length == 5,
                    "fall snapshots expose bounded time and bone identities");
                for (int i = 0; i < 10; i++) runtime.Step(.02f);
                PublishLivingPhysics(); PresentLivingFalls();
                LiveSeverRuntimeTests.Check(pool.RigidbodySpawners[0].transform.position.y < 1.95f,
                    "completed external physics poses drive the live skeleton");
                LivingRigs[player].RecoveryBody.Position = new Vector3(4, .25f, 3);
                LivingRigs[player].EndsAt = -1;
                UpdateLivingFalls();
                LiveSeverRuntimeTests.Check(runtime.Count == 0 && runtime.Groups.Count == 0 && player.IsInPronePose &&
                    player.BodyAnimatorCommon.enabled && player._characterController.isEnabled,
                    "fall completion releases physics and restores prone animation");
                LiveSeverRuntimeTests.Check(pool.RigidbodySpawners[0].Rigidbody == null &&
                    pool.RigidbodySpawners[0].transform.localPosition == bind,
                    "native ragdoll resources and bind pose are restored once");
                LiveSeverRuntimeTests.Check(Vector3.Distance(player.Transform.Original.position, new Vector3(4, 0, 3)) < .01f && player.Teleported,
                    "recovery uses final pelvis ground location through native teleport without a navmesh");
                LiveSeverRuntimeTests.Check(Vector3.Distance(ResolveLivingRecoveryRoot(new Vector3(30, .3f, 30), Vector3.zero),
                    new Vector3(30, .15f, 30)) < .01f,
                    "missing ground and navigation retain the settled location rather than the shot position");
                LivingRigs[player].BlendEndsAt = -1; UpdateLivingFalls();
                LiveSeverRuntimeTests.Check(!LivingFallActive(player), "blend completion removes the temporary rig");
                player.MovementContext.IsInPronePose = false;
                BotSeverStateService.IsRestricted = false; runtime.FailAt = 2;
                LiveSeverRuntimeTests.Check(!BeginLivingFall(player, out _) && runtime.Count == 0 && runtime.Groups.Count == 0 &&
                    player.BodyAnimatorCommon.enabled && player._characterController.isEnabled && !player.IsInPronePose,
                    "partial body admission rolls back native and external resources");
                runtime.FailAt = 0; BotSeverStateService.IsRestricted = true;
                LiveSeverRuntimeTests.Check(BeginLivingFall(player, out _), "repeat fall can reacquire cleaned native resources");
                player.HealthController.IsAlive = false; UpdateLivingFalls();
                LiveSeverRuntimeTests.Check(!LivingFallActive(player) && runtime.Count == 0 && PhysicsExtensions.UpdateController.Total == 0,
                    "death during a fall retires all physics resources");
                player.HealthController.IsAlive = true;
                data.Phase = 1; data.Remaining = .7f;
                ReceiveLivingFall(player, data); PresentLivingFalls();
                LiveSeverRuntimeTests.Check(LivingFallActive(player) && runtime.Count == 0 && !player.BodyAnimatorCommon.enabled,
                    "remote fall presents authority poses without local simulation");
                data.Phase = 2; data.Remaining = .2f;
                ReceiveLivingFall(player, data);
                LiveSeverRuntimeTests.Check(player.BodyAnimatorCommon.enabled && player.IsInPronePose,
                    "remote blend restores animation while retaining prone");
                data.Phase = 1; ReceiveLivingFall(player, data);
                LiveSeverRuntimeTests.Check(!player.BodyAnimatorCommon.enabled, "remote second fall freezes a fresh animation lifecycle");
                data.Phase = 0; ReceiveLivingFall(player, data);
                LiveSeverRuntimeTests.Check(!LivingFallActive(player) && player.BodyAnimatorCommon.enabled,
                    "remote prone snapshot cancels temporary presentation");
                VerifyLivingTopology(runtime, player);
                VerifyCorpseHandoff(runtime, player);
                LimbDismembermentSystem.VerifyDeathCancellation(player);
                var gib = new GameObject("pending detached leg"); gib.AddComponent<Rigidbody>();
                int completions = 0;
                LiveSeverRuntimeTests.Check(RegisterLivingGib(gib, Vector3.zero, Vector3.right, LiveSeverRuntimeTests.OneBodyGib(gib),
                    (success, failure) => completions++), "detached leg starts asynchronous admission");
                CancelLivingGib(gib); UpdateLivingFalls();
                LiveSeverRuntimeTests.Check(completions == 0 && LivingGibs.Count == 0 && runtime.Groups.Count == 0,
                    "cancelled cuts cannot receive late gib completion");
                gib = new GameObject("detached leg"); gib.transform.position = new Vector3(8, 3, 0); gib.AddComponent<Rigidbody>();
                var gibShape = gib.AddComponent<BoxCollider>();
                RegisterLivingGib(gib, gib.transform.position, Vector3.up, LiveSeverRuntimeTests.OneBodyGib(gib),
                    (success, failure) => { if (success) completions++; });
                UpdateLivingFalls();
                LiveSeverRuntimeTests.Check(completions == 1 && runtime.Count == 1 && LivingGibs[0].Bodies[0].Body.Velocity.y == 2,
                    "admitted detached leg receives its launch velocity exactly once");
                LiveSeverRuntimeTests.Check(gib.GetComponent<Rigidbody>().isKinematic && !gib.GetComponent<Rigidbody>().useGravity,
                    "Unity gib shell remains parked after the gravity-enabled snapshot");
                for (int i = 0; i < 50; i++) runtime.Step(.02f);
                PublishLivingPhysics(); PresentLivingFalls();
                LiveSeverRuntimeTests.Check(LivingGibs[0].Bodies[0].Body.Velocity.y < -7f && gib.transform.position.y < 2.5f,
                    "upward launched gib falls under captured gravity instead of flying continuously");
                LiveSeverRuntimeTests.Check(gibShape.enabled && !gibShape.isTrigger && gibShape.excludeLayers.value == ~0,
                    "admitted detached leg exposes a ballistic query shape without Unity contacts");
                uint gibGroup = LivingGibs[0].Group;
                runtime.Groups.Remove(gibGroup);
                float lateral = LivingGibs[0].Bodies[0].Body.Velocity.x;
                LiveSeverRuntimeTests.Check(TryApplyLivingGibPointImpulse(gibShape, Vector3.right * 5f, LivingGibs[0].Bodies[0].Body.WorldCenterOfMass, out _),
                    "bullets hitting a living detached leg reach its external body");
                runtime.Step(.02f);
                LiveSeverRuntimeTests.Check(LivingGibs[0].Bodies[0].Body.Velocity.x > lateral + 1f && runtime.Groups.Contains(gibGroup),
                    "bullet impulse moves the detached leg after refreshing its environment coverage");
                var otherShape = new GameObject("unrelated collider").AddComponent<BoxCollider>();
                LiveSeverRuntimeTests.Check(!TryApplyLivingGibPointImpulse(otherShape, Vector3.right, Vector3.zero, out _),
                    "unrelated colliders do not resolve to a living detached leg");
                UnityEngine.Object.DestroyImmediate(otherShape.gameObject);
                lateral = LivingGibs[0].Bodies[0].Body.Velocity.x;
                Vector3 gibCenter = LivingGibs[0].Bodies[0].Body.WorldCenterOfMass;
                LiveSeverRuntimeTests.Check(ApplyLivingGibRadialImpulse(gibCenter + Vector3.right * 50f, 5f, 5f) == 0,
                    "explosions outside their radius leave the detached leg untouched");
                LiveSeverRuntimeTests.Check(ApplyLivingGibRadialImpulse(gibCenter - Vector3.right, 5f, 5f) == 1,
                    "explosions reach a living detached leg");
                runtime.Step(.02f);
                LiveSeverRuntimeTests.Check(LivingGibs[0].Bodies[0].Body.Velocity.x > lateral + .5f,
                    "explosion impulse pushes the detached leg away from the blast");
                ResetLivingFalls();
                LiveSeverRuntimeTests.Check(runtime.Count == 0 && runtime.Groups.Count == 0 && LivingGibs.Count == 0,
                    "raid reset releases detached legs and environment consumers");
                VerifyTwoPieceGib(runtime);
            }
            finally { ResetLivingFalls(); UnityEngine.Object.DestroyImmediate(player.gameObject); UnityEngine.Object.DestroyImmediate(floor); runtime.Dispose(); _externalRuntime = null; }
        }
        /// <summary>
        /// Builds a thigh+calf gib the way the cut transaction does: two sibling segment shells under one root, each with its own
        /// query collider and shape, and a knee <see cref="CharacterJoint"/> on the lower shell connected to the upper one.
        /// </summary>
        private static GameObject CreateTwoPieceGib(Vector3 knee, out DetachedGibAssembly assembly, out BoxCollider upperShape, out BoxCollider lowerShape)
        {
            var root = new GameObject("two-piece leg");
            root.transform.position = knee;
            Rigidbody Segment(string name, Vector3 position, out BoxCollider shape)
            {
                var segment = new GameObject(name);
                segment.transform.SetParent(root.transform, false);
                segment.transform.position = position;
                var body = segment.AddComponent<Rigidbody>(); body.isKinematic = true; body.mass = 4f;
                shape = segment.AddComponent<BoxCollider>(); shape.size = new Vector3(.12f, .4f, .12f);
                return body;
            }
            Rigidbody upper = Segment("Base HumanLThigh1", knee + Vector3.up * .2f, out upperShape);
            Rigidbody lower = Segment("Base HumanLCalf", knee, out lowerShape);
            // Production copies the EFT spawner; the connected anchor is always explicit at the cut pose.
            var joint = lower.gameObject.AddComponent<CharacterJoint>();
            joint.autoConfigureConnectedAnchor = false;
            joint.connectedBody = upper;
            joint.enableCollision = false;
            joint.anchor = Vector3.zero;
            joint.connectedAnchor = upper.transform.InverseTransformPoint(lower.transform.position);
            joint.lowTwistLimit = new SoftJointLimit { limit = -20f };
            joint.highTwistLimit = new SoftJointLimit { limit = 70f };
            joint.swing1Limit = new SoftJointLimit { limit = 10f };
            joint.swing2Limit = new SoftJointLimit { limit = 10f };
            assembly = new DetachedGibAssembly
            {
                Segments = new[]
                {
                    new DetachedGibSegment { Body = upper, Shapes = new[] { new ExternalTransientConvexShape() } },
                    new DetachedGibSegment { Body = lower, Shapes = new[] { new ExternalTransientConvexShape() } }
                },
                Joint = joint,
                NativeChildBone = lower.transform,
                NativeParentBone = upper.transform
            };
            return root;
        }
        private static void VerifyTwoPieceGib(LivingFixtureRuntime runtime)
        {
            // (a) Both segments admitted; exactly one joint, created only once both actors exist.
            int bodies = runtime.Count, joints = runtime.JointCount, successes = 0, failures = 0;
            GameObject gib = CreateTwoPieceGib(new Vector3(12, 3, 0), out DetachedGibAssembly assembly, out BoxCollider upperShape, out BoxCollider lowerShape);
            LiveSeverRuntimeTests.Check(RegisterLivingGib(gib, gib.transform.position, Vector3.up, assembly,
                (success, failure) => { if (success) successes++; else failures++; }) && runtime.Count == bodies && runtime.JointCount == joints,
                "two-piece living gib defers both actors and the knee until creation completes");
            UpdateLivingFalls();
            LivingGib admitted = LivingGibs[LivingGibs.Count - 1];
            LiveSeverRuntimeTests.Check(successes == 1 && failures == 0 && runtime.Count == bodies + 2 && runtime.JointCount == joints + 1 &&
                admitted.Created && admitted.ExternalJoint != null && admitted.Bodies.Length == 2 &&
                admitted.Bodies[0].Body?.IsValid == true && admitted.Bodies[1].Body?.IsValid == true,
                "two-piece living gib admits both segments and exactly one knee joint");
            LiveSeverRuntimeTests.Check(upperShape.enabled && upperShape.excludeLayers.value == ~0 && lowerShape.enabled && lowerShape.excludeLayers.value == ~0,
                "each living gib segment keeps its own ballistic query shape");
            LiveSeverRuntimeTests.Check(!admitted.Bodies[0].Body.IsKinematic && !admitted.Bodies[1].Body.IsKinematic &&
                assembly.Segments[0].Body.maxAngularVelocity == LocalGibJointedMaximumAngularSpeed &&
                assembly.Segments[1].Body.maxAngularVelocity == LocalGibJointedMaximumAngularSpeed,
                "jointed segments are released dynamic at admission with the jointed angular cap");

            // (b) About one second of fall: the calf stays on the knee instead of drifting off the thigh.
            float knee = Vector3.Distance(admitted.Bodies[0].Body.Position, admitted.Bodies[1].Body.Position);
            float worstDrift = 0f, thighStartX = admitted.Bodies[0].Body.Position.x;
            // Kick the calf sideways so the knee has to hold it, not just a shared free fall.
            admitted.Bodies[1].Body.AddForceAtPosition(Vector3.right * 5f, admitted.Bodies[1].Body.WorldCenterOfMass + Vector3.down * .1f, ForceMode.Impulse);
            for (int i = 0; i < 50; i++)
            {
                runtime.Step(.02f);
                worstDrift = Mathf.Max(worstDrift, Mathf.Abs(Vector3.Distance(admitted.Bodies[0].Body.Position, admitted.Bodies[1].Body.Position) - knee));
            }
            PublishLivingPhysics(); PresentLivingFalls();
            Transform upperShell = assembly.Segments[0].Body.transform, lowerShell = assembly.Segments[1].Body.transform;
            // Fixture bodies are 1 kg, so the kick is ~5 m/s: an unjointed calf would leave by metres, and the thigh would not follow.
            LiveSeverRuntimeTests.Check(admitted.Bodies[0].Body.Velocity.y < -7f && worstDrift < .05f &&
                admitted.Bodies[0].Body.Position.x - thighStartX > .5f,
                $"kicked calf stays on the knee and drags the thigh through the fall (drift={worstDrift:F4}m)");
            LiveSeverRuntimeTests.Check((upperShell.position - admitted.Bodies[0].Body.Position).sqrMagnitude < 1e-6f &&
                (lowerShell.position - admitted.Bodies[1].Body.Position).sqrMagnitude < 1e-6f && gib.transform.position == new Vector3(12, 3, 0),
                "each segment shell presents its own external body while the gib root stays put");

            // (d) Retirement destroys the knee before either actor; the fixture throws on the reverse order.
            CancelLivingGib(gib);
            LiveSeverRuntimeTests.Check(runtime.Count == bodies && runtime.JointCount == joints && failures == 0,
                "retiring a jointed living gib destroys the knee before its actors and reports no late completion");

            // (c) A failed second segment retires the first segment's actor, creates no joint, and fails once.
            runtime.ResetTransientAttempts();
            runtime.FailTransientAt = 2;
            successes = 0; failures = 0;
            gib = CreateTwoPieceGib(new Vector3(16, 3, 0), out assembly, out _, out _);
            RegisterLivingGib(gib, gib.transform.position, Vector3.up, assembly,
                (success, failure) => { if (success) successes++; else failures++; });
            UpdateLivingFalls();
            UpdateLivingFalls();
            runtime.FailTransientAt = 0;
            LiveSeverRuntimeTests.Check(successes == 0 && failures == 1 && runtime.Count == bodies && runtime.JointCount == joints &&
                !LivingGibs.Exists(candidate => candidate.Root == gib),
                "a failed second segment retires the first segment's actor and reports failure exactly once");
        }
        private static void VerifyLivingTopology(LivingFixtureRuntime runtime, Player player)
        {
            var pool = player.GetComponent<PlayerPoolObject>();
            LiveSeverRuntimeTests.Check(BeginLivingFall(player, out _), "intact jointed skeleton starts for the impulse control");
            var intact = LivingRigs[player];
            intact.Bodies.Find(b => b.Bone.name == "Base HumanLCalf").External.AddForce(Vector3.right * 100, ForceMode.Impulse);
            for (int i = 0; i < 10; i++) runtime.Step(.02f);
            LiveSeverRuntimeTests.Check(intact.RecoveryBody.External.Velocity.x > 1f,
                "fixture joints transmit an intact calf impulse to the pelvis");
            CancelLivingFall(player);
            foreach (EBodyPart part in new[] { EBodyPart.LeftLeg, EBodyPart.RightLeg })
                foreach (LimbSeverLevel level in new[] { LimbSeverLevel.Proximal, LimbSeverLevel.Distal })
                {
                    BotSeverStateService.Clear(player);
                    LiveSeverRuntimeTests.Check(BeginLivingFall(player, out _), "jointed fall starts before cut commit: " + part + " " + level);
                    var rig = LivingRigs[player];
                    IExternalPhysicsBody removed = rig.Bodies.Find(b => b.Bone.name == (part == EBodyPart.LeftLeg ? "Base HumanLCalf" : "Base HumanRCalf")).External;
                    int kept = level == LimbSeverLevel.Proximal ? 3 : 4;
                    BotSeverStateService.Commit(player, part, level);
                    SeverLivingLeg(player, part, level);
                    LiveSeverRuntimeTests.Check(runtime.Count == kept && runtime.JointCount == kept - 1 && !removed.IsValid,
                        "cut retires all missing actors and boundary/internal joints: " + part + " " + level);
                    LiveSeverRuntimeTests.Check(runtime.Mass == kept && rig.Bodies.Count == kept &&
                        pool.RigidbodySpawners.Length == 5 && Array.TrueForAll(pool.RigidbodySpawners, b => b.Rigidbody != null && b.Rigidbody.isKinematic) &&
                        PhysicsExtensions.UpdateController.Total == 0,
                        "missing limb has no solver mass while all native shells stay parked: " + part + " " + level);
                    removed.AddForce(Vector3.right * 1000, ForceMode.Impulse);
                    for (int i = 0; i < 5; i++) runtime.Step(.02f);
                    PublishLivingPhysics();
                    LiveSeverRuntimeTests.Check(Mathf.Abs(rig.RecoveryBody.External.Velocity.x) < .01f,
                        "retired leg cannot transmit an impulse to the pelvis: " + part + " " + level);
                    var snapshot = new BotSeverData(); CaptureLivingFall(player, ref snapshot);
                    LiveSeverRuntimeTests.Check(snapshot.BonePaths.Length == kept, "authority snapshot omits severed bodies: " + part + " " + level);
                    CancelLivingFall(player);
                    LiveSeverRuntimeTests.Check(runtime.Count == 0 && runtime.JointCount == 0 && runtime.Groups.Count == 0 &&
                        Array.TrueForAll(pool.RigidbodySpawners, b => b.Rigidbody == null), "cut cleanup preserves reusable skeleton: " + part + " " + level);
                    LiveSeverRuntimeTests.Check(BeginLivingFall(player, out _) && runtime.Count == kept && runtime.JointCount == kept - 1 &&
                        PhysicsExtensions.UpdateController.Total == 0 && Array.TrueForAll(pool.RigidbodySpawners, b => b.Rigidbody.isKinematic),
                        "later falls never recreate missing external segments: " + part + " " + level);
                    EBodyPart other = part == EBodyPart.LeftLeg ? EBodyPart.RightLeg : EBodyPart.LeftLeg;
                    BotSeverStateService.Commit(player, other, LimbSeverLevel.Proximal);
                    SeverLivingLeg(player, other, LimbSeverLevel.Proximal);
                    LiveSeverRuntimeTests.Check(runtime.Count == kept - 2 && runtime.JointCount == kept - 3,
                        "second cut prunes an existing fall before another solver step: " + part + " " + level);
                    SeverLivingLeg(player, other, LimbSeverLevel.Proximal);
                    LiveSeverRuntimeTests.Check(runtime.Count == kept - 2 && runtime.JointCount == kept - 3,
                        "duplicate cut retirement is idempotent: " + part + " " + level);
                    CancelLivingFall(player);
                }
            BotSeverStateService.Clear(player);
            LiveSeverRuntimeTests.Check(BeginLivingFall(player, out _), "full topology can be recreated for an unsevered actor");
            var data = new BotSeverData(); CaptureLivingFall(player, ref data); CancelLivingFall(player);
            ReceiveLivingFall(player, data);
            LiveSeverRuntimeTests.Check(LivingRigs[player].Bodies.Count == 5 && runtime.Count == 0, "remote jointed skeleton has presentation only");
            data.BonePaths = new[] { "Base HumanPelvis", "Base HumanPelvis/Base HumanRThigh1", "Base HumanPelvis/Base HumanRThigh1/Base HumanRCalf" };
            data.Positions = new[] { Vector3.up, Vector3.up, Vector3.up };
            data.Rotations = new[] { Quaternion.identity, Quaternion.identity, Quaternion.identity };
            ReceiveLivingFall(player, data);
            var retiredBone = player.PlayerBones.LeftThigh1.Original;
            LiveSeverRuntimeTests.Check(LivingRigs[player].Bodies.Count == 3 && !LivingRigs[player].Bodies.Exists(b => b.Bone == retiredBone),
                "remote snapshots remove previously cached missing leg poses");
            PresentLivingFalls(); retiredBone.position = new Vector3(40, 40, 40); PresentLivingFalls();
            LiveSeverRuntimeTests.Check(retiredBone.position == new Vector3(40, 40, 40), "remote presentation no longer writes retired bone poses");
            data.BonePaths = new[] { "Base HumanPelvis" }; data.Positions = new[] { Vector3.up }; data.Rotations = new[] { Quaternion.identity };
            ReceiveLivingFall(player, data);
            LiveSeverRuntimeTests.Check(LivingRigs[player].Bodies.Count == 1, "remote second cut reconciles to the latest authority topology");
            CancelLivingFall(player);
            runtime.FailJointAt = 3;
            LiveSeverRuntimeTests.Check(!BeginLivingFall(player, out _) && runtime.Count == 0 && runtime.JointCount == 0 &&
                PhysicsExtensions.UpdateController.Total == 0 && player.BodyAnimatorCommon.enabled && player._characterController.isEnabled,
                "partial joint admission retires constraints before actors and restores animation");
            runtime.FailJointAt = 0;
        }
        private static void VerifyCorpseHandoff(LivingFixtureRuntime runtime, Player player)
        {
            var pool = player.GetComponent<PlayerPoolObject>();
            var corpse = player.gameObject.AddComponent<Corpse>(); corpse.PlayerProfileID = player.ProfileId;
            foreach (var injury in new[] { (EBodyPart.LeftLeg, LimbSeverLevel.Proximal, false, false),
                (EBodyPart.LeftLeg, LimbSeverLevel.Distal, false, false), (EBodyPart.RightLeg, LimbSeverLevel.Proximal, false, false),
                (EBodyPart.RightLeg, LimbSeverLevel.Distal, false, false), (EBodyPart.LeftLeg, LimbSeverLevel.Proximal, true, false),
                (EBodyPart.RightLeg, LimbSeverLevel.Distal, false, true) })
                {
                    EBodyPart part = injury.Item1; LimbSeverLevel level = injury.Item2; bool both = injury.Item3;
                    EBodyPart other = part == EBodyPart.LeftLeg ? EBodyPart.RightLeg : EBodyPart.LeftLeg;
                    foreach (var spawner in pool.RigidbodySpawners) foreach (Collider collider in spawner.GetComponents<Collider>()) collider.enabled = true;
                    player.HealthController.IsAlive = true; BotSeverStateService.Clear(player);
                    LiveSeverRuntimeTests.Check(BeginLivingFall(player, out _), "live-to-corpse fixture starts: " + part + " " + level);
                    BotSeverStateService.Commit(player, part, level); SeverLivingLeg(player, part, level);
                    foreach (Collider collider in RagdollCoordinator.GetLivingLimbColliders(player, part, level)) collider.enabled = false;
                    if (both)
                    {
                        BotSeverStateService.Commit(player, other, LimbSeverLevel.Distal); SeverLivingLeg(player, other, LimbSeverLevel.Distal);
                        foreach (Collider collider in RagdollCoordinator.GetLivingLimbColliders(player, other, LimbSeverLevel.Distal)) collider.enabled = false;
                    }
                    Rigidbody preservedPelvis = null;
                    Vector3 deathPelvis = Vector3.zero;
                    if (injury.Item4)
                    {
                        preservedPelvis = pool.RigidbodySpawners[0].Rigidbody;
                        var falling = LivingRigs[player];
                        foreach (var body in falling.Bodies) body.Position += Vector3.right * 2f;
                        deathPelvis = falling.RecoveryBody.Position;
                        player.HealthController.IsAlive = false; CancelLivingFall(player, forDeath: true);
                        LiveSeverRuntimeTests.Check(runtime.Count == 0 && !LivingFallActive(player) && preservedPelvis == pool.RigidbodySpawners[0].Rigidbody &&
                            Array.TrueForAll(pool.RigidbodySpawners, b => b.Rigidbody != null && b.Rigidbody.isKinematic) && PhysicsExtensions.UpdateController.Total == 0,
                            "death during a fall releases external ownership while preserving native shells for synchronous corpse reuse");
                        LiveSeverRuntimeTests.Check(Vector3.Distance(preservedPelvis.position, deathPelvis) < .001f,
                            "death handoff preserves the final living physics pose instead of restoring the animated bind pose");
                    }
                    else { CancelLivingFall(player); player.HealthController.IsAlive = false; }
                    PreserveLivingSeverForCorpse(player, part, level);
                    if (both) PreserveLivingSeverForCorpse(player, other, LimbSeverLevel.Distal);
                    var native = new CorpseRagdoll(pool.RigidbodySpawners, pool.JointSpawners, null, Vector3.zero, 10,
                        CollisionDetectionMode.Discrete, corpse, (s, t) => false, player.PlayerBody, true, () => { }, false, false);
                    if (injury.Item4) LiveSeverRuntimeTests.Check(preservedPelvis == pool.RigidbodySpawners[0].Rigidbody && !preservedPelvis.isKinematic,
                        "native corpse startup reuses the existing living shell without a deferred destruction race");
                    var rig = new ShadowRig { Corpse = corpse, NativeRagdoll = native, ExternalGroup = ++_externalGroupSequence,
                        CoreBodyCount = pool.RigidbodySpawners.Length };
                    int retained = (level == LimbSeverLevel.Proximal ? 3 : 4) - (both ? 1 : 0);
                    try
                    {
                        var disabled = RagdollCoordinator.GetLivingLimbColliders(player, part, level);
                        LiveSeverRuntimeTests.Check(disabled.Length > 0 && !disabled[0].enabled &&
                            GetAttachedBodyColliders(disabled[0].GetComponentInParent<Rigidbody>(true)).Contains(disabled[0]),
                            "disabled live hit colliders retain structural body ownership at death: " + part + " " + level);
                        foreach (var spawner in pool.RigidbodySpawners)
                        {
                            if (!TryCreateBody(rig, spawner.Rigidbody, BodyHierarchyPath.RelativeTo(player.PlayerBody.SkeletonRootJoint.transform, spawner.transform), true, out string failure))
                                throw new Exception("corpse body admission: " + failure);
                            rig.CoreBodies.Add(rig.BodiesByNative[spawner.Rigidbody]);
                        }
                        LiveSeverRuntimeTests.Check(rig.CoreBodies.Count == 5 && rig.PermanentlyDisabledBodies.Count == 5 - retained,
                            "corpse preserves all pose indices without requiring missing-limb colliders: " + part + " " + level);
                        LiveSeverRuntimeTests.Check(TryCloneJoints(rig, out _) && runtime.JointCount == retained - 1,
                            "corpse never attaches constraints to missing anatomy: " + part + " " + level);
                        ApplyPendingColliderDisable(rig);
                        bool inert = true;
                        foreach (var body in rig.PermanentlyDisabledBodies)
                            inert &= body.Proxy.isKinematic && runtime.ShapeCount(((ExternalShadowBodyProxy)body.Proxy).ExternalBody) == 0;
                        LiveSeverRuntimeTests.Check(inert && runtime.DynamicCount == retained && !PendingColliderDisables.ContainsKey(player.ProfileId),
                            "corpse missing segments have no shapes or dynamic mass: " + part + " " + level);
                        foreach (var body in rig.Bodies)
                        {
                            PhysicsExtensions.UpdateController.UnsupportRigidbody(body.Native); body.Native.isKinematic = true;
                        }
                        for (int i = 0; i < 10; i++) runtime.Step(.02f);
                        LiveSeverRuntimeTests.Check(PhysicsExtensions.UpdateController.Total == 0 && rig.CenterBody.Proxy.position.y < player.Transform.Original.position.y + 1.95f,
                            "retained corpse simulates with sole external ownership after a living cut: " + part + " " + level);
                        if (!both)
                        {
                            ApplyColliderDisable(rig, CaptureColliderDisable(RagdollCoordinator.GetLivingLimbColliders(player, other, LimbSeverLevel.Distal)));
                            LiveSeverRuntimeTests.Check(runtime.DynamicCount < retained && runtime.JointCount < retained - 1 && rig.CoreBodies.Count == 5,
                                "postmortem cut can still park intact segments and retire their joints: " + part + " " + level);
                        }
                        else LiveSeverRuntimeTests.Check(runtime.DynamicCount == 2 && rig.PermanentlyDisabledBodies.Count == 3,
                            "both committed leg cuts survive death with consistent corpse topology");
                    }
                    finally
                    {
                        foreach (var joint in rig.ExternalJoints) _externalRuntime.DestroyJoint(joint.Joint);
                        foreach (var body in rig.Bodies) _externalRuntime.DestroyBody(((ExternalShadowBodyProxy)body.Proxy).ExternalBody);
                        foreach (var joint in pool.JointSpawners) joint.Remove();
                        foreach (var body in pool.RigidbodySpawners) { PhysicsExtensions.UpdateController.UnsupportRigidbody(body.Rigidbody); body.Remove(); }
                        PendingColliderDisables.Remove(player.ProfileId);
                    }
                }
            BotSeverStateService.Clear(player); player.HealthController.IsAlive = true;
            foreach (var spawner in pool.RigidbodySpawners) foreach (Collider collider in spawner.GetComponents<Collider>()) collider.enabled = true;
            var missing = pool.RigidbodySpawners[2]; missing.Create();
            var intactRig = new ShadowRig { Corpse = corpse };
            Collider intactCollider = missing.GetComponent<Collider>(); UnityEngine.Object.DestroyImmediate(intactCollider);
            LiveSeverRuntimeTests.Check(!TryCreateBody(intactRig, missing.Rigidbody, "intact calf", true, out _),
                "an unknown intact body without colliders still fails admission");
            missing.gameObject.AddComponent<BoxCollider>().size = Vector3.one * .2f; missing.Remove();
            var filterHost = new GameObject("simulated collider filter"); var filterBody = filterHost.AddComponent<Rigidbody>();
            var simulatedBox = filterHost.AddComponent<BoxCollider>();
            filterHost.AddComponent<BoxCollider>().isTrigger = true;
            var dormantChild = new GameObject("dormant"); dormantChild.transform.SetParent(filterHost.transform, false);
            dormantChild.AddComponent<BoxCollider>().enabled = false;
            var handsWeapon = new GameObject("hands weapon"); handsWeapon.transform.SetParent(filterHost.transform, false);
            handsWeapon.AddComponent<BoxCollider>();
            var foreignRoot = new GameObject("foreign body"); foreignRoot.transform.SetParent(filterHost.transform, false);
            foreignRoot.AddComponent<Rigidbody>(); var foreignBox = foreignRoot.AddComponent<BoxCollider>();
            var structuralColliders = GetAttachedBodyColliders(filterBody); structuralColliders.Add(foreignBox);
            var filterRig = new ShadowRig { HandsWeaponRoot = handsWeapon.transform };
            var simulatedColliders = new List<Collider>();
            GetSimulatedBodyColliders(filterRig, filterBody, structuralColliders, simulatedColliders);
            LiveSeverRuntimeTests.Check(simulatedColliders.Count == 1 && simulatedColliders[0] == simulatedBox &&
                filterRig.SkippedTriggerColliders == 1 && filterRig.SkippedInactiveColliders == 1 &&
                filterRig.SkippedForeignBodyColliders == 1 && filterRig.SkippedWeaponColliders == 1,
                "bone bodies simulate only enabled non-trigger colliders they own outside the hands weapon, counted by reason");
            UnityEngine.Object.DestroyImmediate(filterHost);
        }
    }
}

namespace EFT
{
    public sealed class TransformRef { public Transform Original; }
    public sealed class FixtureHealth { public bool IsAlive = true; }
    public sealed class FixtureEnabled { public bool enabled = true; }
    public sealed class FixtureController { public bool isEnabled = true; }
    public sealed class FixturePom { public void Off() { } public void On() { } }
    public sealed class FixtureMover { public void MovementPause(float duration, bool force) { } public void MovementResume() { } }
    public sealed class FixtureOwner { public FixtureMover Mover = new FixtureMover(); }
    public sealed class FixtureAI { public FixtureOwner BotOwner = new FixtureOwner(); }
    public sealed class FixtureBones { public TransformRef Pelvis, LeftThigh1, RightThigh1; public BodyPartCollider[] BodyPartColliders; public Collider[] ArmorPlateColliders = Array.Empty<Collider>(); }
    public sealed class BodyPartCollider { public Collider Collider; public EBodyPartColliderType BodyPartColliderType; }
    public sealed class FixtureAnimator { public void SetProneStateForce() { } }
    public sealed class FixtureMovement
    { public bool IsInPronePose; public FixtureAnimator PlayerAnimator = new FixtureAnimator(); public void ReleaseDoorIfInteractingWithOne() { } }
    public sealed class Player : MonoBehaviour
    {
        [Flags] public enum EAnimatorMask { Body = 1, Arms = 2 }
        public sealed class FirearmController { public bool Pressed = true; public void SetTriggerPressed(bool pressed) { Pressed = pressed; } }
        public TransformRef Transform;
        public string ProfileId = Guid.NewGuid().ToString("N");
        public PlayerBody PlayerBody;
        public FixtureHealth HealthController = new FixtureHealth();
        public FixtureEnabled BodyAnimatorCommon = new FixtureEnabled(), ArmsAnimatorCommon = new FixtureEnabled();
        public FixtureController _characterController = new FixtureController();
        public FixturePom POM = new FixturePom();
        public FixtureMovement MovementContext = new FixtureMovement();
        public FixtureAI AIData = new FixtureAI();
        public FixtureBones PlayerBones = new FixtureBones();
        public object HandsController = new FirearmController();
        public EAnimatorMask EnabledAnimators = EAnimatorMask.Body | EAnimatorMask.Arms;
        public Vector3 Velocity;
        public bool UsedSimplifiedSkeleton;
        public bool Teleported;
        public void Teleport(Vector3 position, bool onServerToo) { Transform.Original.position = position; Teleported = true; }
        public bool IsInPronePose => MovementContext.IsInPronePose;
    }
    public sealed class PlayerBody : MonoBehaviour { public GameObject SkeletonRootJoint; public bool IsVisible = true; }
    public sealed class EFTHardSettings { public static EFTHardSettings Instance = new EFTHardSettings(); public float CorpseMaxDepenetrationVelocity = 10; }
}
namespace EFT.AssetsManager
{
    public sealed class PlayerPoolObject : MonoBehaviour
    { public RigidbodySpawner[] RigidbodySpawners; public CharacterJointSpawner[] JointSpawners; public object PlayerRigidbodySleepHierarchy; }
    public sealed class RigidbodySpawner : MonoBehaviour
    {
        public Rigidbody Rigidbody;
        public void Create() { if (Rigidbody == null) Rigidbody = gameObject.AddComponent<Rigidbody>(); }
        public void Remove() { if (Rigidbody != null) UnityEngine.Object.DestroyImmediate(Rigidbody); Rigidbody = null; }
    }
    public sealed class CharacterJointSpawner : MonoBehaviour
    {
        public RigidbodySpawner Connected;
        private CharacterJoint _joint;
        public Joint Create()
        {
            if (_joint == null) { _joint = gameObject.AddComponent<CharacterJoint>(); _joint.connectedBody = Connected.Rigidbody; }
            return _joint;
        }
        public void Remove() { if (_joint != null) UnityEngine.Object.DestroyImmediate(_joint); _joint = null; }
    }
}
namespace EFT.Interactive
{
    public sealed class Corpse : MonoBehaviour { public string PlayerProfileID; }
    public sealed class CorpseRagdoll
    {
        public CharacterJointSpawner[] _jointSpawners;
        public CorpseRagdoll(RigidbodySpawner[] bodies, CharacterJointSpawner[] joints, object hierarchy,
            Vector3 velocity, float depenetration, CollisionDetectionMode mode, MonoBehaviour owner,
            Func<bool, float, bool> sleep, PlayerBody body, bool visible, Action done, bool keep, bool putToSleep)
        { _jointSpawners = joints; foreach (var spawner in bodies) { spawner.Create(); spawner.Rigidbody.isKinematic = false; PhysicsExtensions.UpdateController.Support(spawner.Rigidbody); } foreach (var joint in joints) joint.Create(); }
    }
}
public static class PhysicsExtensions
{
    public static class UpdateController
    {
        private static readonly Dictionary<Rigidbody, int> Bodies = new Dictionary<Rigidbody, int>();
        public static int Total => Bodies.Count;
        public static int Count(Rigidbody body) => Bodies.TryGetValue(body, out int count) ? count : 0;
        public static void Support(Rigidbody body) => Bodies[body] = Count(body) + 1;
        public static void UnsupportRigidbody(Rigidbody body) { if (Count(body) <= 1) Bodies.Remove(body); else Bodies[body]--; }
    }
}
namespace Rupture.Health
{
    internal static partial class BotSeverStateService
    {
        internal sealed class Actor { internal readonly BotSeverPolicy Policy = new BotSeverPolicy(); internal readonly LimbSeverLevel[] Levels = new LimbSeverLevel[2]; }
        private static readonly Dictionary<Player, Actor> Actors = new Dictionary<Player, Actor>();
        internal static bool IsRestricted = true;
        internal static bool Restricted(Player player) => IsRestricted;
        internal static void EnforceProne(Player player) => player.MovementContext.IsInPronePose = true;
        internal static Actor Get(Player player) => Actors.TryGetValue(player, out Actor actor) ? actor : null;
        internal static EBodyPart Part(int leg) => leg == 0 ? EBodyPart.LeftLeg : EBodyPart.RightLeg;
        internal static void Clear(Player player) => Actors.Remove(player);
        internal static void Commit(Player player, EBodyPart part, LimbSeverLevel level)
        {
            if (!Actors.TryGetValue(player, out Actor actor)) Actors[player] = actor = new Actor();
            int leg = part == EBodyPart.LeftLeg ? 0 : 1; actor.Policy.Sever(leg); actor.Levels[leg] = level;
        }
        internal static void Publish(object actor, bool reliable) { }
    }
}
public enum EBodyPart { LeftArm, RightArm, LeftLeg, RightLeg }
public enum EBodyPartColliderType { LeftForearm, LeftUpperArm, RightForearm, RightUpperArm, LeftCalf, LeftThigh, RightCalf, RightThigh }
namespace Rupture.Dismemberment.Classes.Limbs
{
    internal static partial class LimbDismembermentSystem
    {
        private enum SeverCompletionStatus { Committed, Failed, Cancelled }
        private readonly struct SeverCompletion
        { internal SeverCompletion(SeverCompletionStatus status, LimbSeverLevel level, string failure) { } }
        private sealed class Work { internal bool Cancelled, Completed; }
        private sealed class PendingSever
        {
            internal bool Living, Committed;
            internal PlayerTarget Target;
            internal GameObject GibRoot;
            internal Work GeometryJob, ColliderBakeJob;
            internal List<object> Prepared;
            internal string ReservationKey;
            internal LimbSeverLevel Level;
            internal Action<SeverCompletion> Completion;
        }
        private sealed class PlayerTarget { internal Player Player; }
        private sealed class DeferredGibCleanup { internal GameObject Root; internal Work Job; }
        private static PendingSever _active;
        private static readonly Queue<PendingSever> Pending = new Queue<PendingSever>();
        private static readonly HashSet<string> Reservations = new HashSet<string>();
        private static readonly List<DeferredGibCleanup> DeferredGibCleanups = new List<DeferredGibCleanup>();
        private static void DestroyPrepared(List<object> prepared) => throw new NotSupportedException("prepared geometry is outside cancellation fixture");
        internal static void VerifyDeathCancellation(Player player)
        {
            Player other = LiveSeverRuntimeTests.Actor();
            int cancelled = 0;
            var gib = new GameObject("uncommitted living gib"); gib.AddComponent<Rigidbody>();
            ShadowRagdollWorld.RegisterLivingGib(gib, Vector3.zero, Vector3.up, LiveSeverRuntimeTests.OneBodyGib(gib), (s, f) => throw new Exception("late completion after death"));
            var active = new PendingSever { Living = true, Target = new PlayerTarget { Player = player }, GibRoot = gib,
                ReservationKey = "dead-live-active", Completion = _ => cancelled++ };
            var queued = new PendingSever { Living = true, Target = new PlayerTarget { Player = player }, GeometryJob = new Work(),
                ReservationKey = "dead-live-queued", Completion = _ => cancelled++ };
            var otherFirst = new PendingSever { Living = true, Target = new PlayerTarget { Player = other }, ReservationKey = "other-first" };
            var corpse = new PendingSever { Living = false, Target = new PlayerTarget { Player = player }, ReservationKey = "corpse" };
            var otherLast = new PendingSever { Living = true, Target = new PlayerTarget { Player = other }, ReservationKey = "other-last" };
            _active = active; Pending.Enqueue(otherFirst); Pending.Enqueue(queued); Pending.Enqueue(corpse); Pending.Enqueue(otherLast);
            foreach (var item in new[] { active, queued, otherFirst, corpse, otherLast }) Reservations.Add(item.ReservationKey);
            try
            {
                CancelLivingCuts(player);
                LiveSeverRuntimeTests.Check(_active == null && cancelled == 2 && queued.GeometryJob.Cancelled &&
                    !Reservations.Contains(active.ReservationKey) && !Reservations.Contains(queued.ReservationKey),
                    "death immediately cancels active and queued live cuts and releases their reservations");
                LiveSeverRuntimeTests.Check(Pending.Count == 3 && Pending.Dequeue() == otherFirst && Pending.Dequeue() == corpse && Pending.Dequeue() == otherLast,
                    "death cancellation preserves other actors and corpse cut queue order");
                CancelLivingCuts(player);
                LiveSeverRuntimeTests.Check(cancelled == 2, "repeated death cancellation cannot complete a live cut twice");
            }
            finally { _active = null; Pending.Clear(); Reservations.Clear(); UnityEngine.Object.DestroyImmediate(other.gameObject); }
        }
        internal static bool TryGetLimbSegment(Player player, EBodyPart part, LimbSeverLevel level, out Transform start, out Transform end)
        {
            Transform thigh = (part == EBodyPart.LeftLeg ? player.PlayerBones.LeftThigh1 : player.PlayerBones.RightThigh1).Original;
            Transform calf = thigh.GetChild(0); start = level == LimbSeverLevel.Proximal ? thigh : calf;
            end = level == LimbSeverLevel.Proximal ? calf : calf.GetChild(0); return true;
        }
    }
}
namespace Rupture
{
    internal static class RupturePlugin { internal static FixtureLog Log = new FixtureLog(); }
    internal sealed class FixtureLog { internal void LogWarning(string value) => Debug.LogWarning(value); internal void LogError(string value) => Debug.LogError(value); }
}

internal sealed class LivingFixtureRuntime : IExternalPhysicsRuntime
{
    private readonly Scene _scene = SceneManager.CreateScene("living external fixture", new CreateSceneParameters(LocalPhysicsMode.Physics3D));
    private readonly List<FixtureBody> _bodies = new List<FixtureBody>();
    private readonly List<FixtureJoint> _joints = new List<FixtureJoint>();
    internal readonly HashSet<uint> Groups = new HashSet<uint>();
    internal int FailAt;
    internal int FailJointAt;
    /// <summary>1-based transient creation (counted from the last reset) whose ticket reports Failed when polled; 0 never fails.</summary>
    internal int FailTransientAt;
    private int _transientAttempt;
    internal int Count => _bodies.Count;
    internal int JointCount => _joints.Count;
    internal int DynamicCount => _bodies.FindAll(body => !body.Native.isKinematic).Count;
    internal int ShapeCount(IExternalPhysicsBody body) => ((FixtureBody)body).Native.GetComponents<Collider>().Length;
    internal float Mass { get { float mass = 0; foreach (var body in _bodies) mass += body.Native.mass; return mass; } }
    private int _attempt;
    private int _jointAttempt;
    internal void Step(float delta) => _scene.GetPhysicsScene().Simulate(delta);
    private FixtureBody Create(Rigidbody native, int shapes = 1, bool kinematic = false)
    {
        var obj = new GameObject("external fixture body"); SceneManager.MoveGameObjectToScene(obj, _scene);
        obj.transform.SetPositionAndRotation(native.position, native.rotation);
        if (shapes > 0) obj.AddComponent<BoxCollider>().size = Vector3.one * .2f;
        var body = new FixtureBody(obj.AddComponent<Rigidbody>()); body.Native.isKinematic = kinematic;
        _bodies.Add(body); return body;
    }
    private sealed class FixtureBody : IExternalPhysicsBody
    {
        internal readonly Rigidbody Native;
        internal FixtureBody(Rigidbody native) { Native = native; }
        public ulong Handle => (ulong)Native.GetInstanceID();
        public Vector3 Position { get => Native.position; set => Native.position = value; }
        public Quaternion Rotation { get => Native.rotation; set => Native.rotation = value; }
        public Vector3 Velocity { get => Native.velocity; set { if (!Native.isKinematic) Native.velocity = value; } }
        public Vector3 AngularVelocity { get => Native.angularVelocity; set { if (!Native.isKinematic) Native.angularVelocity = value; } }
        public Vector3 CenterOfMass => Native.centerOfMass;
        public Vector3 WorldCenterOfMass => Native.worldCenterOfMass;
        public bool IsKinematic { get => Native.isKinematic; set => Native.isKinematic = value; }
        public bool CollisionEnabled { get => Native.detectCollisions; set => Native.detectCollisions = value; }
        public bool IsSleeping => Native.IsSleeping();
        public bool IsValid => Native != null;
        public void WakeUp() => Native.WakeUp();
        public void AddForce(Vector3 force, ForceMode mode) { if (IsValid) Native.AddForce(force, mode); }
        public void AddForceAtPosition(Vector3 force, Vector3 point, ForceMode mode) => Native.AddForceAtPosition(force, point, mode);
        public void AddTorque(Vector3 torque, ForceMode mode) => Native.AddTorque(torque, mode);
        public void GetPreviousPose(out Vector3 position, out Quaternion rotation) { position = Native.position; rotation = Native.rotation; }
    }
    private sealed class FixtureJoint : IExternalPhysicsJoint
    {
        internal readonly FixtureBody Body, Connected;
        internal readonly CharacterJoint Native;
        internal FixtureJoint(FixtureBody body, FixtureBody connected, CharacterJoint native)
        { Body = body; Connected = connected; Native = native; }
        public ulong Handle => (ulong)Native.GetInstanceID();
        public bool IsValid => Native != null;
        public bool IsBroken => !IsValid;
    }
    private sealed class Creation : IExternalBodyCreation
    {
        private readonly LivingFixtureRuntime _runtime; private readonly Rigidbody _native; private readonly bool _gravity, _kinematic, _fail; private bool _cancelled;
        internal Creation(LivingFixtureRuntime runtime, Rigidbody native, bool kinematic, bool fail)
        { _runtime = runtime; _native = native; _gravity = native.useGravity; _kinematic = kinematic; _fail = fail; }
        public double WorkerMilliseconds => 0;
        public ExternalBodyCreationStatus Poll(out IExternalPhysicsBody body, out string failure)
        {
            failure = null;
            if (_fail && !_cancelled) { body = null; failure = "fixture transient creation failure"; return ExternalBodyCreationStatus.Failed; }
            var created = _cancelled ? null : _runtime.Create(_native, kinematic: _kinematic);
            if (created != null) created.Native.useGravity = _gravity;
            body = created; return _cancelled ? ExternalBodyCreationStatus.Cancelled : ExternalBodyCreationStatus.Succeeded;
        }
        public void Cancel() => _cancelled = true;
        public void Dispose() { }
    }
    public bool TryCreateBody(Rigidbody native, IReadOnlyList<Collider> colliders, uint group, bool kinematic,
        ExternalCollisionProfile profile, out IExternalPhysicsBody body, out string failure)
    {
        _attempt++; failure = null;
        if (FailAt != 0 && _attempt == FailAt) { _attempt = 0; body = null; failure = "fixture admission failure"; return false; }
        body = Create(native, colliders.Count, kinematic); return true;
    }
    public bool TryCreateBody(Rigidbody n, IReadOnlyList<Collider> c, uint g, bool k, out IExternalPhysicsBody b, out string f)
        => TryCreateBody(n, c, g, k, ExternalCollisionProfile.EnvironmentOnly, out b, out f);
    public bool EnsureEnvironment(uint group, Vector3 center, Vector3 end, out ExternalEnvironmentAcquireResult result, out string failure)
    { Groups.Add(group); _attempt = 0; result = default; failure = null; return true; }
    public void ReleaseEnvironment(uint group) { Groups.Remove(group); _jointAttempt = 0; }
    public IExternalBodyCreation BeginCreateTransientConvexBody(Rigidbody native, IReadOnlyList<ExternalTransientConvexShape> shapes,
        uint group, bool kinematic, ExternalCollisionProfile profile, out string failure)
    {
        failure = null;
        _transientAttempt++;
        return new Creation(this, native, kinematic, FailTransientAt != 0 && _transientAttempt == FailTransientAt);
    }
    internal void ResetTransientAttempts() => _transientAttempt = 0;
    public void DestroyBody(IExternalPhysicsBody body)
    {
        var fixture = (FixtureBody)body;
        if (_joints.Exists(j => j.Body == fixture || j.Connected == fixture)) throw new Exception("actor retired before its constraints");
        _bodies.Remove(fixture); UnityEngine.Object.DestroyImmediate(fixture.Native.gameObject);
    }
    public void Dispose()
    {
        foreach (var j in _joints.ToArray()) DestroyJoint(j);
        foreach (var b in _bodies.ToArray()) DestroyBody(b);
        SceneManager.UnloadSceneAsync(_scene);
    }
    public bool IsInitialized => true;
    public bool IsRaidReady => true;
    public bool NeedsSimulation => Count != 0;
    public bool IsFullPrebake => false;
    public string Failure => null;
    public string Status => "fixture";
    public IReadOnlyList<Bounds> RecentlyMovedBounds => Array.Empty<Bounds>();
    public void Initialize(ExternalBackendOptions options) { }
    public void BeginRaid() { }
    public void NotifySceneLoaded(Scene scene) { }
    public void CaptureEnvironmentChanges() { }
    public bool EnsureCasingEnvironment(uint g, Vector3 c, Vector3 e, out string f) { f = null; return true; }
    public bool TryCreateRoundedBoxBody(Rigidbody n, IReadOnlyList<Collider> c, ExternalRoundedBoxShape s, uint g, bool k, out IExternalPhysicsBody b, out string f)
        => TryCreateBody(n, c, g, k, out b, out f);
    public bool TryCreateBoxBody(Rigidbody n, IReadOnlyList<Collider> c, ExternalBoxShape s, uint g, bool k, out IExternalPhysicsBody b, out string f)
        => TryCreateBody(n, c, g, k, out b, out f);
    public bool TryCreateJoint(CharacterJoint n, IExternalPhysicsBody b, IExternalPhysicsBody c, in AnatomicalJointLimits l, out IExternalPhysicsJoint j, out string f)
    {
        if (b == null || c == null) throw new Exception("joint created before both actors exist");
        _jointAttempt++; f = null;
        if (FailJointAt != 0 && _jointAttempt == FailJointAt) { j = null; f = "fixture joint admission failure"; return false; }
        var body = (FixtureBody)b; var connected = (FixtureBody)c;
        var native = body.Native.gameObject.AddComponent<CharacterJoint>(); native.connectedBody = connected.Native;
        var fixture = new FixtureJoint(body, connected, native); _joints.Add(fixture); j = fixture; return true;
    }
    public void DestroyJoint(IExternalPhysicsJoint joint)
    { var fixture = (FixtureJoint)joint; _joints.Remove(fixture); UnityEngine.Object.DestroyImmediate(fixture.Native); }
    public void IgnoreCollision(Collider a, Collider b) { }
    public bool TryApplyBodyStates(IReadOnlyList<ExternalBodyState> s, out string f) { f = null; return true; }
    public bool SubmitStep(float stepSeconds, int stepCount, out string f) { f = null; for (int i = 0; i < stepCount; i++) Step(stepSeconds); return true; }
    public bool CompleteStep(int t, out ExternalStepResult r, out string f) { r = default; f = null; return true; }
    public void ResetRaid() { }
    public void QueueCasingFrame(ExternalCasingFrame frame) { }
    public ExternalCasingFrame TakeCasingFrame() => null;
}
#endif
