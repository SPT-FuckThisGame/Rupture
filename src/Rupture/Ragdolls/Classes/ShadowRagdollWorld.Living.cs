using System;
using System.Collections.Generic;
using EFT;
using EFT.AssetsManager;
using EFT.Interactive;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Rupture.Dismemberment.Classes.Limbs;
using Rupture.Health;
using Rupture.Ragdolls.External;
using UnityEngine;
using UnityEngine.AI;
using static EFT.Player;

namespace Rupture.Ragdolls.Classes;

internal static partial class ShadowRagdollWorld
{
    private sealed class LivingBody
    {
        internal Rigidbody Native;
        internal Transform Bone;
        internal string Path;
        internal IExternalPhysicsBody External;
        internal Vector3 Position, BlendPosition;
        internal Quaternion Rotation, BlendRotation;
    }
    private sealed class LivingRig
    {
        internal Player Player;
        internal CorpseRagdoll NativeRagdoll;
        internal readonly List<LivingBody> Bodies = new List<LivingBody>();
        internal readonly List<LivingJoint> Joints = new List<LivingJoint>();
        internal LivingBody RecoveryBody;
        internal readonly List<GameObject> ActiveArmor = new List<GameObject>();
        internal EAnimatorMask AnimatorMask;
        internal bool BodyEnabled, ArmsEnabled, ControllerEnabled;
        internal bool Remote;
        internal bool AnimationRestored, WasProne;
        internal uint Group;
        internal float EndsAt, BlendEndsAt;
        internal BotFallPhase Phase;
        internal Vector3 OriginalRoot, PelvisOffset;
        internal Quaternion OriginalRotation;
        internal Vector3[] BindPositions;
        internal Quaternion[] BindRotations;
        internal PlayerPoolObject Pool;
    }
    private sealed class LivingJoint
    {
        internal LivingBody Body, Connected;
        internal IExternalPhysicsJoint External;
    }
    /// <summary>One segment of a living gib: its parked shell, the external actor that drives it, and the inputs that actor is created from.</summary>
    private sealed class LivingGibBody
    {
        internal Rigidbody Native;
        /// <summary><see cref="Native"/>'s transform, held because presentation writes it every frame.</summary>
        internal Transform Shell;
        internal Collider[] Colliders;
        internal ExternalTransientConvexShape[] Shapes;
        internal Vector3 Position, NativeVelocity, Velocity;
        internal Quaternion Rotation;
        internal IExternalBodyCreation Creation;
        internal IExternalPhysicsBody Body;
        internal IShadowBodyProxy Proxy;
    }
    private sealed class LivingGib
    {
        internal GameObject Root;
        /// <summary>Segments, cut side first; a proximal cut's lower segment hangs from segment 0 by <see cref="Joint"/>.</summary>
        internal LivingGibBody[] Bodies;
        internal CharacterJoint Joint;
        internal AnatomicalJointLimits JointLimits;
        internal IExternalPhysicsJoint ExternalJoint;
        /// <summary>Every segment actor (and the joint) exists; until then the gib stays parked.</summary>
        internal bool Created;
        internal uint Group;
        internal float ExpiresAt;
        internal Action<bool, string> Completion;
        /// <summary>Registration inputs kept while the cut waits, parked, for the capture of the corridor it lands in.</summary>
        internal bool AwaitingEnvironment;
        internal Vector3 Point, Direction;
        /// <summary>The corridor captured for this gib and the bounded wait for the next one; an impact on a gib that is still inside the captured corridor does not stop for a capture.</summary>
        internal Vector3 EnvironmentCenter, EnvironmentSweepEnd;
        internal EnvironmentWaitState CorridorWait;
    }
    /// <summary>Living falls are ended by this class, never by the native ragdoll's own stillness test or stop callback.</summary>
    private static Il2CppSystem.Func<bool, float, bool> _livingNeverStill;
    private static Il2CppSystem.Action _livingRagdollStopped;
    private static readonly Dictionary<Player, LivingRig> LivingRigs = new Dictionary<Player, LivingRig>();
    private static readonly List<Player> LivingRemoved = new List<Player>();
    private static readonly List<LivingGib> LivingGibs = new List<LivingGib>();
    internal static bool LivingFallActive(Player player) => player != null && LivingRigs.ContainsKey(player);
    internal static void PreserveLivingSeverForCorpse(Player player, EBodyPart part, LimbSeverLevel level)
    {
        if (player == null || string.IsNullOrEmpty(player.ProfileId) ||
            !LimbDismembermentSystem.TryGetLimbSegment(player, part, level, out Transform root, out _) || root == null) return;
        if (!PendingColliderDisables.TryGetValue(player.ProfileId, out PendingColliderDisable pending))
            PendingColliderDisables[player.ProfileId] = pending = new PendingColliderDisable();
        MergeColliderDisable(pending, RagdollCoordinator.GetLivingLimbColliders(player, part, level));
        if (!pending.RemovedRoots.Contains(root)) pending.RemovedRoots.Add(root);
    }
    internal static void SeverLivingLeg(Player player, EBodyPart part, LimbSeverLevel level)
    {
        if (player == null || !LivingRigs.TryGetValue(player, out LivingRig rig) ||
            !LimbDismembermentSystem.TryGetLimbSegment(player, part, level, out Transform root, out _) || root == null) return;
        bool Removed(LivingBody body) => body != rig.RecoveryBody && body.Bone != null &&
            (body.Bone == root || body.Bone.IsChildOf(root));
        // Retire boundary and internal constraints before their actors. Native bones
        // remain parked for skinning and for EFT's later corpse construction.
        for (int i = rig.Joints.Count - 1; i >= 0; i--)
            if (Removed(rig.Joints[i].Body) || Removed(rig.Joints[i].Connected))
            { _externalRuntime.DestroyJoint(rig.Joints[i].External); rig.Joints.RemoveAt(i); }
        for (int i = rig.Bodies.Count - 1; i >= 0; i--)
            if (Removed(rig.Bodies[i]))
            {
                if (rig.Bodies[i].External != null) _externalRuntime.DestroyBody(rig.Bodies[i].External);
                rig.Bodies.RemoveAt(i);
            }
    }
    internal static bool BeginLivingFall(Player player, out string failure)
    {
        failure = null;
        if (LivingRigs.ContainsKey(player)) return true;
        if (!EnsureScene(out failure)) return false;
        if (player?.HealthController?.IsAlive != true || player.UsedSimplifiedSkeleton)
        { failure = "a living humanoid skeleton is required"; return false; }
        LivingRig rig = null;
        try
        {
            rig = FreezeLiving(player, false);
            if (rig.Pool.RigidbodySpawners.Length > 32) throw new InvalidOperationException("living skeleton exceeds 32 bodies");
            rig.Group = ++_externalGroupSequence;
            _livingNeverStill ??= (Func<bool, float, bool>)((sleeping, elapsed) => false);
            _livingRagdollStopped ??= (Action)(() => { });
            rig.NativeRagdoll = new CorpseRagdoll(rig.Pool.RigidbodySpawners, rig.Pool.JointSpawners,
                rig.Pool.PlayerRigidbodySleepHierarchy, player.Velocity, EFTHardSettings.Instance.CorpseMaxDepenetrationVelocity,
                CollisionDetectionMode.Discrete, player, _livingNeverStill, player.PlayerBody,
                (Func<bool>)player.PlayerBody.IsVisible, _livingRagdollStopped, false, false);
            Transform skeleton = player.PlayerBody.SkeletonRootJoint.transform;
            Vector3 startVelocity = player.Velocity;
            startVelocity.y = 0f; // a single step up or down reads as many m/s, see RootVelocityExperiment.MissingVertical
            var byNative = new Dictionary<Rigidbody, LivingBody>();
            foreach (RigidbodySpawner spawner in rig.Pool.RigidbodySpawners)
            {
                Rigidbody native = spawner.Rigidbody;
                if (BotSeverStateService.RemovedLivingBone(player, native.transform)) continue;
                var colliders = new List<Collider>();
                foreach (Collider collider in native.GetComponentsInChildren<Collider>(true))
                    if (collider.attachedRigidbody == native && !collider.isTrigger) colliders.Add(collider);
                UseRagdollSolverIterations(native);
                if (!_externalRuntime.TryCreateBody(native, colliders, rig.Group, false, ExternalCollisionProfile.EnvironmentOnly,
                    out IExternalPhysicsBody external, out failure)) throw new InvalidOperationException(failure);
                var body = new LivingBody { Native = native, Bone = native.transform, External = external,
                    Path = BodyHierarchyPath.RelativeTo(skeleton, native.transform), Position = native.position, Rotation = native.rotation };
                external.Velocity = startVelocity;
                rig.Bodies.Add(body); byNative[native] = body;
                if (body.Bone == player.PlayerBones.Pelvis.Original) rig.RecoveryBody = body;
                if (body.Path == null) throw new InvalidOperationException("living body is outside the replicated skeleton");
            }
            foreach (CharacterJointSpawner spawner in rig.Pool.JointSpawners)
            {
                CharacterJoint joint = (CharacterJoint)spawner.Create();
                Rigidbody native = joint.GetComponent<Rigidbody>();
                if (joint.connectedBody != null && byNative.TryGetValue(native, out LivingBody body) &&
                    byNative.TryGetValue(joint.connectedBody, out LivingBody connected))
                {
                    if (!HumanJointAnatomy.TryGet(native.name, joint.connectedBody.name, out AnatomicalJointLimits limits))
                        throw new InvalidOperationException($"no anatomical limits for the joint {native.name} -> {joint.connectedBody.name}");
                    if (!_externalRuntime.TryCreateJoint(joint, body.External, connected.External, limits, out IExternalPhysicsJoint external, out failure))
                        throw new InvalidOperationException(failure);
                    rig.Joints.Add(new LivingJoint { Body = body, Connected = connected, External = external });
                }
            }
            _environmentSyncFallbacks++;
            if (rig.Bodies.Count == 0 || !_externalRuntime.EnsureEnvironment(rig.Group, player.Transform.Original.position,
                player.Transform.Original.position + startVelocity, out _, out failure)) throw new InvalidOperationException(failure ?? "empty living rig");
            foreach (RigidbodySpawner spawner in rig.Pool.RigidbodySpawners)
            {
                Rigidbody native = spawner.Rigidbody;
                int count = GetSupportCount(native);
                for (int i = 0; i < count; i++) PhysicsExtensions.UpdateController.UnsupportRigidbody(native);
                native.collisionDetectionMode = CollisionDetectionMode.Discrete;
                native.isKinematic = true;
            }
            rig.RecoveryBody ??= rig.Bodies[0];
            rig.PelvisOffset = rig.RecoveryBody.Position - rig.OriginalRoot;
            // Standing pelvis height is not a valid offset for prone recovery.
            rig.PelvisOffset.y = 0f;
            rig.EndsAt = Time.realtimeSinceStartup + BotSeverPolicy.FallSeconds;
            rig.Phase = BotFallPhase.Falling;
            LivingRigs.Add(player, rig);
            return true;
        }
        catch (Exception exception)
        {
            failure = exception.Message;
            if (rig != null) ReleaseLiving(rig, false);
            return false;
        }
    }
    private static LivingRig FreezeLiving(Player player, bool remote)
    {
        PlayerPoolObject pool = player.GetComponent<PlayerPoolObject>();
        if (pool == null || pool.RigidbodySpawners == null || pool.RigidbodySpawners.Length == 0)
            throw new InvalidOperationException("player pool ragdoll resources are unavailable");
        var rig = new LivingRig { Player = player, Pool = pool, Remote = remote,
            AnimatorMask = player.EnabledAnimators, BodyEnabled = player.BodyAnimatorCommon.enabled,
            ArmsEnabled = player.ArmsAnimatorCommon.enabled, ControllerEnabled = player._characterController.isEnabled,
            OriginalRoot = player.Transform.Original.position, OriginalRotation = player.Transform.Original.rotation, WasProne = player.IsInPronePose,
            BindPositions = new Vector3[pool.RigidbodySpawners.Length], BindRotations = new Quaternion[pool.RigidbodySpawners.Length] };
        for (int i = 0; i < pool.RigidbodySpawners.Length; i++)
        { rig.BindPositions[i] = pool.RigidbodySpawners[i].transform.localPosition; rig.BindRotations[i] = pool.RigidbodySpawners[i].transform.localRotation; }
        foreach (var armor in player.PlayerBones.ArmorPlateColliders)
            if (armor != null && armor.gameObject.activeSelf) rig.ActiveArmor.Add(armor.gameObject);
        try
        {
            player.MovementContext.ReleaseDoorIfInteractingWithOne();
            if (player.HandsController is Player.FirearmController firearm) firearm.SetTriggerPressed(false);
            player.EnabledAnimators = 0; player.BodyAnimatorCommon.enabled = false; player.ArmsAnimatorCommon.enabled = false;
            player._characterController.isEnabled = false; player.POM.Off();
            player.AIData?.BotOwner?.Mover?.MovementPause(1.2f, false);
            return rig;
        }
        catch { RestoreLivingAnimation(rig); throw; }
    }
    private static void RestoreLivingAnimation(LivingRig rig, bool preserveNative = false)
    {
        if (rig.AnimationRestored) return;
        rig.AnimationRestored = true;
        Player player = rig.Player;
        if (player == null) return;
        foreach (GameObject armor in rig.ActiveArmor) if (armor != null) armor.SetActive(true);
        if (rig.NativeRagdoll != null)
        {
            if (!preserveNative)
            {
                foreach (CharacterJointSpawner joint in rig.Pool.JointSpawners) joint.Remove();
                foreach (RigidbodySpawner body in rig.Pool.RigidbodySpawners)
                {
                    if (body.Rigidbody != null) { PhysicsExtensions.UpdateController.UnsupportRigidbody(body.Rigidbody); body.Rigidbody.isKinematic = true; }
                    body.Remove();
                }
            }
            rig.NativeRagdoll = null;
        }
        for (int i = 0; !preserveNative && i < rig.Pool.RigidbodySpawners.Length; i++)
        {
            Transform bone = rig.Pool.RigidbodySpawners[i].transform;
            bone.localPosition = rig.BindPositions[i]; bone.localRotation = rig.BindRotations[i];
        }
        player.EnabledAnimators = rig.AnimatorMask;
        player.BodyAnimatorCommon.enabled = rig.BodyEnabled; player.ArmsAnimatorCommon.enabled = rig.ArmsEnabled;
        player._characterController.isEnabled = rig.ControllerEnabled; player.POM.On();
        if (player.HealthController?.IsAlive == true && player.MovementContext != null)
        {
            if (BotSeverStateService.Restricted(player))
            { BotSeverStateService.EnforceProne(player); player.MovementContext.PlayerAnimator.SetProneStateForce(); }
            else player.MovementContext.IsInPronePose = rig.WasProne;
            player.AIData?.BotOwner?.Mover?.MovementResume();
        }
    }
    private static void ReleaseLiving(LivingRig rig, bool keepBlend, bool preserveNative = false)
    {
        if (_externalRuntime != null)
        {
            foreach (var joint in rig.Joints) _externalRuntime.DestroyJoint(joint.External);
            rig.Joints.Clear();
            foreach (LivingBody body in rig.Bodies) if (body.External != null)
            { _externalRuntime.DestroyBody(body.External); body.External = null; }
            if (rig.Group != 0) _externalRuntime.ReleaseEnvironment(rig.Group);
            rig.Group = 0;
        }
        RestoreLivingAnimation(rig, preserveNative);
        if (!keepBlend && rig.Player != null) LivingRigs.Remove(rig.Player);
    }
    internal static void CancelLivingFall(Player player, bool forDeath = false)
    {
        if (player == null || !LivingRigs.TryGetValue(player, out LivingRig rig)) return;
        bool preserveNative = forDeath && rig.NativeRagdoll != null;
        if (preserveNative)
        {
            // OnDead creates the native corpse synchronously. Destroying these
            // pooled components here would leave deferred Unity destruction
            // racing the replacement spawners in the same frame. EFT can reuse
            // the parked shells and joints at the last completed living pose.
            rig.Bodies.Sort((left, right) => GetHierarchyDepth(left.Bone).CompareTo(GetHierarchyDepth(right.Bone)));
            foreach (LivingBody body in rig.Bodies) if (body.Native != null)
            { body.Native.position = body.Position; body.Native.rotation = body.Rotation; }
        }
        ReleaseLiving(rig, false, preserveNative);
    }
    private static void UpdateLivingFalls()
    {
        LivingRemoved.Clear();
        foreach (var pair in LivingRigs)
        {
            LivingRig rig = pair.Value;
            if (rig.Player == null || rig.Player.HealthController?.IsAlive != true) { LivingRemoved.Add(pair.Key); continue; }
            if (rig.Phase == BotFallPhase.Falling && Time.realtimeSinceStartup >= rig.EndsAt)
            {
                foreach (LivingBody body in rig.Bodies) { body.BlendPosition = body.Position; body.BlendRotation = body.Rotation; }
                if (!rig.Remote)
                {
                    Vector3 root = ResolveLivingRecoveryRoot(rig.RecoveryBody.Position, rig.PelvisOffset);
                    // Use EFT's movement transform and reset its height/flying history.
                    rig.Player.Teleport(root, true);
                }
                ReleaseLiving(rig, true); rig.Phase = BotFallPhase.Blending;
                rig.BlendEndsAt = Time.realtimeSinceStartup + BotSeverPolicy.BlendSeconds;
                var actor = BotSeverStateService.Get(rig.Player);
                if (actor != null) BotSeverStateService.Publish(actor, true);
            }
            else if (rig.Phase == BotFallPhase.Blending && Time.realtimeSinceStartup >= rig.BlendEndsAt)
                LivingRemoved.Add(pair.Key);
        }
        foreach (Player player in LivingRemoved)
            if (LivingRigs.TryGetValue(player, out LivingRig rig)) { ReleaseLiving(rig, false); LivingRigs.Remove(player);
                var actor = BotSeverStateService.Get(player); if (actor != null) BotSeverStateService.Publish(actor, true); }
        for (int i = LivingGibs.Count - 1; i >= 0; i--)
        {
            LivingGib gib = LivingGibs[i];
            if (gib.Root == null || Time.realtimeSinceStartup > gib.ExpiresAt)
            { DestroyLivingGib(gib); LivingGibs.RemoveAt(i); continue; }
            if (gib.AwaitingEnvironment)
            {
                // The cut stays parked until the corridor it lands in is captured; a failure retires it like a failed creation.
                string waitFailure;
                EnvironmentAcquisition acquisition = AcquireLivingGibEnvironment(gib, gib.Point, gib.Point + gib.Direction, out waitFailure);
                if (acquisition == EnvironmentAcquisition.Pending) continue;
                if (acquisition == EnvironmentAcquisition.Acquired)
                {
                    gib.AwaitingEnvironment = false;
                    try { acquisition = StartLivingGibBody(gib, out waitFailure) ? EnvironmentAcquisition.Acquired : EnvironmentAcquisition.Failed; }
                    catch (Exception exception) { waitFailure = exception.Message; acquisition = EnvironmentAcquisition.Failed; }
                }
                if (acquisition == EnvironmentAcquisition.Failed)
                { gib.Completion?.Invoke(false, waitFailure); gib.Completion = null; DestroyLivingGib(gib); LivingGibs.RemoveAt(i); continue; }
            }
            if (!gib.Created)
            {
                bool waiting = false;
                string failure = null;
                foreach (LivingGibBody body in gib.Bodies)
                {
                    if (body.Creation == null) continue;
                    var status = body.Creation.Poll(out var created, out string bodyFailure);
                    if (status == ExternalBodyCreationStatus.Pending) { waiting = true; continue; }
                    body.Creation.Dispose(); body.Creation = null;
                    if (status == ExternalBodyCreationStatus.Succeeded && created != null) body.Body = created;
                    else failure ??= bodyFailure ?? status.ToString();
                }
                if (failure == null && waiting) continue;
                // One failed segment retires the whole limb; the knee/elbow joins the segments once all exist.
                if (failure == null && gib.Joint != null && !_externalRuntime.TryCreateJoint(gib.Joint, gib.Bodies[1].Body,
                    gib.Bodies[0].Body, gib.JointLimits, out gib.ExternalJoint, out failure)) failure ??= "living gib joint unavailable";
                if (failure != null)
                { gib.Completion?.Invoke(false, failure); gib.Completion = null; DestroyLivingGib(gib); LivingGibs.RemoveAt(i); continue; }
                // Segments were created kinematic so no step could separate them before the joint existed; release them together.
                foreach (LivingGibBody body in gib.Bodies)
                {
                    body.Body.IsKinematic = false;
                    body.Body.Velocity = body.Velocity;
                    body.Body.WakeUp();
                    body.Proxy = new ExternalShadowBodyProxy(body.Body, body.Native);
                    // Like corpse gibs, keep enabled ballistic query shapes on the parked
                    // shell so bullets and blasts can find the externally simulated body.
                    foreach (Collider collider in body.Colliders) ConfigureLocalGibQueryCollider(collider);
                }
                gib.Created = true;
                gib.Completion?.Invoke(true, null); gib.Completion = null;
            }
            if (gib.Root == null || Time.realtimeSinceStartup > gib.ExpiresAt) { DestroyLivingGib(gib); LivingGibs.RemoveAt(i); }
        }
    }
    private static Il2CppReferenceArray<Collider> _livingRecoveryOverlap;
    private static Il2CppReferenceArray<Collider> LivingRecoveryOverlap => _livingRecoveryOverlap ??= new Il2CppReferenceArray<Collider>(1);
    internal static Vector3 ResolveLivingRecoveryRoot(Vector3 pelvis, Vector3 horizontalOffset)
    {
        Vector3 root = pelvis - new Vector3(horizontalOffset.x, 0f, horizontalOffset.z);
        if (Physics.Raycast(root + Vector3.up * .75f, Vector3.down, out RaycastHit ground, 2.5f,
            _localEnvironmentMask, QueryTriggerInteraction.Ignore) && ground.normal.y > .25f)
            root.y = ground.point.y;
        else root.y -= .15f;
        // Physics.CheckCapsule is not in this player; any one overlapping collider answers the same question.
        if (NavMesh.SamplePosition(root, out NavMeshHit hit, 1.5f, NavMesh.AllAreas) &&
            Mathf.Abs(hit.position.y - root.y) <= .75f && Physics.OverlapCapsuleNonAlloc(hit.position + Vector3.up * .3f,
                hit.position + Vector3.up * .6f, .2f, LivingRecoveryOverlap, _localEnvironmentMask, QueryTriggerInteraction.Ignore) == 0)
            return hit.position;
        // Navmesh gaps or nearby obstructions must not teleport back to the shot.
        // The native prone controller resolves remaining local contact on resume.
        return root;
    }
    /// <summary>Copies completed living-fall poses for snapshots, recovery and death handover; drawing is <see cref="PresentLivingFalls"/>.</summary>
    private static void PublishLivingPhysics()
    {
        foreach (LivingRig rig in LivingRigs.Values)
            if (!rig.Remote && rig.Phase == BotFallPhase.Falling)
                foreach (LivingBody body in rig.Bodies) if (body.External?.IsValid == true)
                { body.Position = body.External.Position; body.Rotation = body.External.Rotation; }
    }
    /// <summary>
    /// Per frame: draws locally simulated fall bones and living gibs between their previous- and latest-batch pose at
    /// <see cref="PresentationAlpha"/>; remote falls draw the authority's snapshot pose as received.
    /// </summary>
    private static void PresentLivingFalls()
    {
        float alpha = PresentationAlpha;
        foreach (LivingGib gib in LivingGibs) if (gib.Root != null && gib.Created)
            foreach (LivingGibBody body in gib.Bodies) if (body.Native != null && body.Body?.IsValid == true)
            {
                PresentedPose.Sample(body.Body, alpha, out Vector3 gibPosition, out Quaternion gibRotation);
                body.Shell.SetPositionAndRotation(gibPosition, gibRotation);
            }
        foreach (LivingRig rig in LivingRigs.Values)
            foreach (LivingBody body in rig.Bodies)
            {
                if (body.Bone == null) continue;
                if (rig.Phase == BotFallPhase.Falling)
                {
                    if (!rig.Remote && body.External?.IsValid == true)
                    {
                        PresentedPose.Sample(body.External, alpha, out Vector3 position, out Quaternion rotation);
                        body.Bone.SetPositionAndRotation(position, rotation);
                    }
                    else body.Bone.SetPositionAndRotation(body.Position, body.Rotation);
                }
                else
                {
                    float blend = Mathf.Clamp01(1f - (rig.BlendEndsAt - Time.realtimeSinceStartup) / BotSeverPolicy.BlendSeconds);
                    body.Bone.SetPositionAndRotation(Vector3.Lerp(body.BlendPosition, body.Bone.position, blend),
                        Quaternion.Slerp(body.BlendRotation, body.Bone.rotation, blend));
                }
            }
    }
    internal static void CaptureLivingFall(Player player, ref BotSeverData data)
    {
        if (!LivingRigs.TryGetValue(player, out LivingRig rig)) return;
        data.Phase = (byte)rig.Phase;
        data.Remaining = Mathf.Clamp((rig.Phase == BotFallPhase.Falling ? rig.EndsAt : rig.BlendEndsAt) - Time.realtimeSinceStartup, 0f, 1.2f);
        int count = rig.Bodies.Count;
        data.BonePaths = new string[count]; data.Positions = new Vector3[count]; data.Rotations = new Quaternion[count];
        for (int i = 0; i < count; i++)
        { data.BonePaths[i] = rig.Bodies[i].Path; data.Positions[i] = rig.Bodies[i].Position; data.Rotations[i] = rig.Bodies[i].Rotation; }
    }
    internal static void ReceiveLivingFall(Player player, BotSeverData data)
    {
        if (data.Phase == 0) { CancelLivingFall(player); return; }
        if (LivingRigs.TryGetValue(player, out LivingRig previous) && previous.AnimationRestored && data.Phase == (byte)BotFallPhase.Falling)
            CancelLivingFall(player);
        if (!LivingRigs.TryGetValue(player, out LivingRig rig))
        {
            try { rig = FreezeLiving(player, true); LivingRigs[player] = rig; }
            catch (Exception exception) { RupturePlugin.Log.LogWarning("RPT remote living fall unavailable: " + exception.Message); return; }
        }
        rig.Phase = (BotFallPhase)data.Phase;
        rig.EndsAt = Time.realtimeSinceStartup + data.Remaining;
        Transform skeleton = player.PlayerBody.SkeletonRootJoint.transform;
        // A later cut changes the authority's topology during the same fall.
        // Rebuild presentation membership on every snapshot so retired bones
        // cannot keep receiving an obsolete world pose.
        var previousBodies = new Dictionary<string, LivingBody>();
        foreach (LivingBody body in rig.Bodies) previousBodies[body.Path] = body;
        rig.Bodies.Clear();
        for (int i = 0; i < (data.BonePaths?.Length ?? 0); i++)
        {
            string path = data.BonePaths[i];
            if (!previousBodies.TryGetValue(path, out LivingBody body))
            {
                Transform bone = string.IsNullOrEmpty(path) || path == "." ? skeleton : skeleton.Find(path);
                if (bone == null) continue;
                body = new LivingBody { Bone = bone, Path = path };
            }
            body.Position = data.Positions[i]; body.Rotation = data.Rotations[i];
            rig.Bodies.Add(body);
        }
        if (rig.Phase == BotFallPhase.Blending)
        {
            foreach (LivingBody body in rig.Bodies) { body.BlendPosition = body.Position; body.BlendRotation = body.Rotation; }
            player.Transform.Original.SetPositionAndRotation(data.RootPosition, data.RootRotation);
            RestoreLivingAnimation(rig); rig.BlendEndsAt = Time.realtimeSinceStartup + Mathf.Min(data.Remaining, .2f);
        }
    }
    /// <summary>
    /// Registers a living bot's severed limb. Each segment of <paramref name="assembly"/> gets its own external actor; a jointed
    /// limb's knee/elbow keeps its anatomical limits, like a living fall's own joints.
    /// </summary>
    internal static bool RegisterLivingGib(GameObject root, Vector3 point, Vector3 direction,
        DetachedGibAssembly assembly, Action<bool, string> completion)
    {
        if (!EnsureScene(out string failure)) { completion?.Invoke(false, failure); return false; }
        if (LivingGibs.Count >= 128)
        { completion?.Invoke(false, "living detached-limb capacity reached"); return false; }
        if (root == null || assembly == null || !assembly.IsComplete) { completion?.Invoke(false, "living gib segments missing"); return false; }
        AnatomicalJointLimits jointLimits = default;
        if (assembly.Joint != null && !assembly.TryGetJointLimits(out jointLimits))
        { completion?.Invoke(false, "living gib joint has no anatomical limits"); return false; }
        var bodies = new LivingGibBody[assembly.Segments.Length];
        for (int i = 0; i < bodies.Length; i++)
        {
            Rigidbody native = assembly.Segments[i].Body;
            Transform shell = native.transform;
            bodies[i] = new LivingGibBody { Native = native, Shell = shell, Shapes = assembly.Segments[i].Shapes, Position = shell.position,
                Rotation = shell.rotation, NativeVelocity = native.linearVelocity };
        }
        uint group = ++_externalGroupSequence;
        var gib = new LivingGib { Root = root, Bodies = bodies, Joint = assembly.Joint,
            JointLimits = jointLimits,
            Group = group, Point = point, Direction = direction, Completion = completion, ExpiresAt = Time.realtimeSinceStartup + 120f };
        switch (AcquireLivingGibEnvironment(gib, point, point + direction, out failure))
        {
            case EnvironmentAcquisition.Failed:
                _externalRuntime.ReleaseEnvironment(group); completion?.Invoke(false, failure ?? "living gib environment unavailable"); return false;
            case EnvironmentAcquisition.Pending:
                // Parked like a created gib shell until its corridor is captured; UpdateLivingFalls starts the body then.
                gib.AwaitingEnvironment = true;
                ParkLocalDetachedEffectShell(root);
                LivingGibs.Add(gib);
                return true;
        }
        try
        {
            if (!StartLivingGibBody(gib, out failure)) { _externalRuntime.ReleaseEnvironment(group); completion?.Invoke(false, failure); return false; }
        }
        catch { _externalRuntime.ReleaseEnvironment(group); throw; }
        LivingGibs.Add(gib);
        return true;
    }
    /// <summary>Starts the external actors of a registered living gib once its environment exists; false (nothing left begun) when the backend refused one.</summary>
    private static bool StartLivingGibBody(LivingGib gib, out string failure)
    {
        failure = null;
        try
        {
            foreach (LivingGibBody body in gib.Bodies)
            {
                Rigidbody native = body.Native;
                // Each segment shell owns its own shapes; disabled shapes report no attachedRigidbody.
                var colliders = new List<Collider>();
                foreach (Collider collider in native.GetComponentsInChildren<Collider>(true))
                    if (!collider.isTrigger) colliders.Add(collider);
                // Capture dynamic gravity/CCD state and the intended transform before
                // parking the Unity presentation shell. The backend snapshots these now.
                native.isKinematic = false;
                native.position = body.Position; native.rotation = body.Rotation; native.useGravity = true;
                native.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                native.maxDepenetrationVelocity = LocalGibMaximumDepenetrationSpeed;
                native.maxAngularVelocity = gib.Joint != null ? LocalGibJointedMaximumAngularSpeed : LocalGibMaximumAngularSpeed;
                // Kinematic until admission: a step that runs before every segment and the joint exist must not move any segment.
                body.Creation = _externalRuntime.BeginCreateTransientConvexBody(native, body.Shapes, gib.Group, true,
                    ExternalCollisionProfile.EnvironmentOnly, out failure);
                native.collisionDetectionMode = CollisionDetectionMode.Discrete;
                native.isKinematic = true;
                if (body.Creation == null) { CancelLivingGibCreations(gib); return false; }
                body.Colliders = colliders.ToArray();
                // The segments translate together: the same bounded launch for each.
                body.Velocity = Vector3.ClampMagnitude(body.NativeVelocity + Vector3.ClampMagnitude(gib.Direction, 1f) * 2f, LocalGibMaximumInitialLaunchSpeed);
            }
            return true;
        }
        catch
        {
            CancelLivingGibCreations(gib);
            throw;
        }
        finally { ParkLocalDetachedEffectShell(gib.Root); }
    }
    private static void CancelLivingGibCreations(LivingGib gib)
    {
        foreach (LivingGibBody body in gib.Bodies)
        {
            body.Creation?.Cancel(); body.Creation?.Dispose(); body.Creation = null;
        }
    }
    internal static void CancelLivingGib(GameObject root)
    {
        for (int i = LivingGibs.Count - 1; i >= 0; i--) if (LivingGibs[i].Root == root)
        {
            // A cancelled cut must never receive a late registration completion.
            LivingGibs[i].Completion = null;
            DestroyLivingGib(LivingGibs[i]); LivingGibs.RemoveAt(i);
        }
    }
    // Living gibs stay owned here after their bot dies: the corpse may be far from
    // where the limb landed, so they are not adopted into the corpse shadow rig.
    internal static bool TryApplyLivingGibPointImpulse(Collider hitCollider, Vector3 impulse, Vector3 worldPoint, out string bodyName)
    {
        bodyName = null;
        Rigidbody hitBody = hitCollider.attachedRigidbody;
        foreach (LivingGib gib in LivingGibs)
        {
            if (!gib.Created) continue;
            foreach (LivingGibBody body in gib.Bodies)
            {
                if (body.Native == null || body.Proxy == null || body.Body?.IsValid != true ||
                    (hitBody != body.Native && !hitCollider.transform.IsChildOf(body.Native.transform))) continue;
                Vector3 center = body.Proxy.worldCenterOfMass;
                if (!EnsureLivingGibEnvironment(gib, center, center + Vector3.ClampMagnitude(impulse, 2f))) return false;
                // A jointed limb moves as one: every segment wakes, the hit segment takes the impulse.
                foreach (LivingGibBody segment in gib.Bodies) segment.Proxy?.WakeUp();
                body.Proxy.AddForceAtPosition(impulse, worldPoint, ForceMode.Impulse);
                body.Proxy.WakeUp();
                bodyName = body.Native.name;
                return true;
            }
        }
        return false;
    }
    internal static int ApplyLivingGibRadialImpulse(Vector3 origin, float radius, float force)
    {
        int affected = 0;
        foreach (LivingGib gib in LivingGibs)
        {
            if (!gib.Created) continue;
            foreach (LivingGibBody body in gib.Bodies)
            {
                if (body.Proxy == null || body.Body?.IsValid != true) continue;
                Vector3 center = body.Proxy.worldCenterOfMass;
                Vector3 offset = center - origin;
                if (offset.sqrMagnitude > radius * radius ||
                    !EnsureLivingGibEnvironment(gib, center, center + offset.normalized * 2f)) continue;
                if (ApplyRadialImpulse(body.Proxy, origin, radius, force)) { body.Proxy.WakeUp(); affected++; }
            }
        }
        return affected;
    }
    private static bool EnsureLivingGibEnvironment(LivingGib gib, Vector3 center, Vector3 sweepEnd)
    {
        if (_externalRuntime == null) return false;
        if (_externalRuntime.IsFullPrebake) return true;
        // Spawn coverage only surrounds the cut point; an impact can move the limb elsewhere. The gib keeps simulating inside the
        // corridor already captured for it while the capture of the corridor the impact points at runs in the background, and
        // only waits on a synchronous capture once it has left what was captured.
        switch (PollEnvironment(gib.Group, ref gib.CorridorWait, center, sweepEnd, Time.realtimeSinceStartup, out Vector3 boundCenter, out Vector3 boundSweepEnd))
        {
            case EnvironmentWait.Ready:
                gib.EnvironmentCenter = boundCenter; gib.EnvironmentSweepEnd = boundSweepEnd;
                return true;
            case EnvironmentWait.Pending:
                if (CorridorCovers(center, gib.EnvironmentCenter, gib.EnvironmentSweepEnd)) return true;
                break;
        }
        return AcquireLivingGibSynchronously(gib, center, sweepEnd, out _) == EnvironmentAcquisition.Acquired;
    }
    /// <summary>Environment for a registering gib: the non-blocking route first (Pending while the capture runs), the synchronous one when it is unavailable or its wait ran out.</summary>
    private static EnvironmentAcquisition AcquireLivingGibEnvironment(LivingGib gib, Vector3 center, Vector3 sweepEnd, out string failure)
    {
        failure = null;
        if (_externalRuntime.IsFullPrebake) return EnvironmentAcquisition.Acquired;
        switch (PollEnvironment(gib.Group, ref gib.CorridorWait, center, sweepEnd, Time.realtimeSinceStartup, out Vector3 boundCenter, out Vector3 boundSweepEnd))
        {
            case EnvironmentWait.Ready:
                gib.EnvironmentCenter = boundCenter; gib.EnvironmentSweepEnd = boundSweepEnd;
                return EnvironmentAcquisition.Acquired;
            case EnvironmentWait.Pending:
                return EnvironmentAcquisition.Pending;
        }
        return AcquireLivingGibSynchronously(gib, center, sweepEnd, out failure);
    }
    private static EnvironmentAcquisition AcquireLivingGibSynchronously(LivingGib gib, Vector3 center, Vector3 sweepEnd, out string failure)
    {
        _environmentSyncFallbacks++;
        gib.CorridorWait.StartedAt = 0f;
        if (!_externalRuntime.EnsureEnvironment(gib.Group, center, sweepEnd, out _, out failure)) return EnvironmentAcquisition.Failed;
        gib.EnvironmentCenter = center; gib.EnvironmentSweepEnd = sweepEnd;
        return EnvironmentAcquisition.Acquired;
    }
    private static void DestroyLivingGib(LivingGib gib)
    {
        // The knee/elbow goes before the actors it joins.
        if (gib.ExternalJoint != null) { _externalRuntime?.DestroyJoint(gib.ExternalJoint); gib.ExternalJoint = null; }
        foreach (LivingGibBody body in gib.Bodies)
        {
            body.Creation?.Cancel(); body.Creation?.Dispose(); body.Creation = null;
            if (body.Body != null) _externalRuntime?.DestroyBody(body.Body);
            body.Body = null; body.Proxy = null;
        }
        if (gib.Group != 0) _externalRuntime?.ReleaseEnvironment(gib.Group);
        if (gib.Root != null) UnityEngine.Object.Destroy(gib.Root);
        gib.Completion?.Invoke(false, "living gib retired"); gib.Completion = null;
    }
    internal static void ResetLivingFalls()
    {
        var rigs = new List<LivingRig>(LivingRigs.Values);
        foreach (LivingRig rig in rigs) ReleaseLiving(rig, false);
        LivingRigs.Clear();
        foreach (LivingGib gib in LivingGibs) DestroyLivingGib(gib);
        LivingGibs.Clear();
    }
}
