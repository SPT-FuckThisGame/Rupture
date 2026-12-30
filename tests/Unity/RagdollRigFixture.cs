#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using Rupture.PhysXBackend;
using Rupture.Ragdolls.External;
using UnityEngine;

/// <summary>
/// Where a rig's joint limits come from: EFT's authored limits centred on the body pose at capture (production) or on the
/// bind pose, or <see cref="HumanJointAnatomy"/>.
/// </summary>
internal enum JointLimitSource
{
    Capture,
    Bind,
    Anatomy
}

/// <summary>Anatomical role of a ragdoll joint, which decides how its angles are measured.</summary>
internal enum JointRole
{
    Hinge,
    Ball,
    Trunk
}

/// <summary>
/// EFT's human corpse ragdoll rebuilt from <see cref="RagdollRigData"/> as Unity bodies, colliders and CharacterJoints in the
/// state CorpseRagdoll.Start leaves them in. The Unity objects are only the capture source; the simulation runs in the
/// production native bridge through <see cref="RagdollRigSimulation"/>.
/// </summary>
internal sealed class RagdollRig : IDisposable
{
    internal const int DeadbodyLayer = 23;
    internal const int EnvironmentLayer = 0;

    /// <summary>World offset that puts the authored pelvis over the origin.</summary>
    private static readonly Vector3 BindOffset = new Vector3(-RagdollRigData.Bodies[0].Position.x, 0f, -RagdollRigData.Bodies[0].Position.z);

    internal readonly GameObject Root;
    internal readonly Rigidbody[] Bodies;
    internal readonly CharacterJoint[] Joints;
    internal readonly List<Collider>[] Colliders;
    internal static readonly int[] JointChild, JointParent, ParentOfBody;
    internal static readonly Vector3[] BindPosition;
    internal static readonly Quaternion[] BindRotation;
    internal static readonly JointRole[] Roles;
    /// <summary>Hinge (twist) axis of each joint in bind-pose world space.</summary>
    internal static readonly Vector3[] BindHinge;
    /// <summary>+1 or -1 so that a positive rotation about <see cref="BindHinge"/> flexes a hinge joint.</summary>
    internal static readonly float[] FlexionSign;
    /// <summary>+1 for right-side joints, -1 for left-side joints, 0 on the midline.</summary>
    internal static readonly float[] Side;
    internal static readonly int BodyCount = RagdollRigData.Bodies.Length;
    internal static readonly int JointCount = RagdollRigData.Joints.Length;
    private static readonly PhysicsMaterial Flesh = new PhysicsMaterial("flesh")
    {
        dynamicFriction = RagdollRigData.FleshDynamicFriction,
        staticFriction = RagdollRigData.FleshStaticFriction,
        bounciness = RagdollRigData.FleshBounciness,
        frictionCombine = PhysicsMaterialCombine.Average,
        bounceCombine = PhysicsMaterialCombine.Average
    };

    static RagdollRig()
    {
        BindPosition = new Vector3[BodyCount];
        BindRotation = new Quaternion[BodyCount];
        ParentOfBody = new int[BodyCount];
        for (int body = 0; body < BodyCount; body++)
        {
            BindPosition[body] = RagdollRigData.Bodies[body].Position + BindOffset;
            BindRotation[body] = RagdollRigData.Bodies[body].Rotation;
            ParentOfBody[body] = -1;
        }
        JointChild = new int[JointCount];
        JointParent = new int[JointCount];
        Roles = new JointRole[JointCount];
        BindHinge = new Vector3[JointCount];
        FlexionSign = new float[JointCount];
        Side = new float[JointCount];
        for (int joint = 0; joint < JointCount; joint++)
        {
            RagdollRigData.Joint data = RagdollRigData.Joints[joint];
            int child = IndexOf(data.Child), parent = IndexOf(data.Parent);
            if (parent >= child) throw new InvalidOperationException("Rig data must list parents before children.");
            JointChild[joint] = child;
            JointParent[joint] = parent;
            ParentOfBody[child] = parent;
            string name = data.Child;
            Roles[joint] = name.Contains("Forearm") || name.Contains("Calf") ? JointRole.Hinge
                : name.Contains("Upperarm") || name.Contains("Thigh") ? JointRole.Ball : JointRole.Trunk;
            Side[joint] = name.StartsWith("Base HumanL", StringComparison.Ordinal) ? -1f : name.StartsWith("Base HumanR", StringComparison.Ordinal) ? 1f : 0f;
            BindHinge[joint] = (BindRotation[child] * data.Axis).normalized;
            Vector3 parentBone = BoneDirection(BindRotation[parent]);
            // A bent elbow at bind fixes its flexion side; a nearly straight knee flexes towards the back of the thigh.
            Vector3 flexed = name.Contains("Calf") ? Vector3.back : BoneDirection(BindRotation[child]);
            FlexionSign[joint] = Vector3.Dot(Vector3.Cross(parentBone, flexed), BindHinge[joint]) >= 0f ? 1f : -1f;
        }
    }

    internal RagdollRig(Vector3[] positions, Quaternion[] rotations)
    {
        Root = new GameObject("rupture ragdoll rig");
        Bodies = new Rigidbody[BodyCount];
        Colliders = new List<Collider>[BodyCount];
        // Bodies are created at the bind pose, as EFT's pool does, and only then moved to the death pose.
        for (int index = 0; index < BodyCount; index++)
        {
            RagdollRigData.Body data = RagdollRigData.Bodies[index];
            GameObject bodyObject = new GameObject(data.Name) { layer = DeadbodyLayer };
            bodyObject.transform.SetParent(Root.transform, false);
            bodyObject.transform.SetPositionAndRotation(BindPosition[index], BindRotation[index]);
            Rigidbody body = bodyObject.AddComponent<Rigidbody>();
            body.mass = data.Mass;
            body.drag = data.Drag;
            body.angularDrag = data.AngularDrag;
            body.useGravity = true;
            body.isKinematic = true;
            Bodies[index] = body;
            Colliders[index] = new List<Collider>();
        }
        foreach (RagdollRigData.Shape shape in RagdollRigData.Shapes)
        {
            int index = IndexOf(shape.Body);
            Transform parent = Bodies[index].transform;
            Transform holder = parent;
            if (shape.Name != shape.Body)
            {
                GameObject holderObject = new GameObject(shape.Name) { layer = DeadbodyLayer };
                holder = holderObject.transform;
                holder.SetParent(parent, false);
                holder.localPosition = shape.LocalPosition;
                holder.localRotation = shape.LocalRotation;
            }
            Collider collider;
            switch (shape.Kind)
            {
            case RagdollRigData.ShapeKind.Box:
                BoxCollider box = holder.gameObject.AddComponent<BoxCollider>();
                box.center = shape.Center;
                box.size = shape.Size;
                collider = box;
                break;
            case RagdollRigData.ShapeKind.Sphere:
                SphereCollider sphere = holder.gameObject.AddComponent<SphereCollider>();
                sphere.center = shape.Center;
                sphere.radius = shape.Radius;
                collider = sphere;
                break;
            default:
                CapsuleCollider capsule = holder.gameObject.AddComponent<CapsuleCollider>();
                capsule.center = shape.Center;
                capsule.radius = shape.Radius;
                capsule.height = shape.Height;
                capsule.direction = shape.Direction;
                collider = capsule;
                break;
            }
            collider.sharedMaterial = shape.Flesh ? Flesh : null;
            Colliders[index].Add(collider);
        }
        Joints = new CharacterJoint[JointCount];
        for (int index = 0; index < JointCount; index++)
        {
            RagdollRigData.Joint data = RagdollRigData.Joints[index];
            Rigidbody child = Bodies[JointChild[index]], parent = Bodies[JointParent[index]];
            CharacterJoint joint = child.gameObject.AddComponent<CharacterJoint>();
            joint.autoConfigureConnectedAnchor = false;
            joint.connectedBody = parent;
            joint.anchor = data.Anchor;
            joint.connectedAnchor = parent.transform.InverseTransformPoint(child.transform.TransformPoint(data.Anchor));
            joint.axis = data.Axis;
            joint.swingAxis = data.SwingAxis;
            joint.enableCollision = data.EnableCollision;
            joint.twistLimitSpring = new SoftJointLimitSpring { spring = data.TwistSpring, damper = data.TwistDamper };
            joint.swingLimitSpring = new SoftJointLimitSpring { spring = data.SwingSpring, damper = data.SwingDamper };
            joint.lowTwistLimit = new SoftJointLimit { limit = data.LowTwist, bounciness = data.Bounciness };
            joint.highTwistLimit = new SoftJointLimit { limit = data.HighTwist, bounciness = data.Bounciness };
            joint.swing1Limit = new SoftJointLimit { limit = data.Swing1, bounciness = data.Bounciness };
            joint.swing2Limit = new SoftJointLimit { limit = data.Swing2, bounciness = data.Bounciness };
            joint.projectionDistance = data.ProjectionDistance;
            joint.projectionAngle = data.ProjectionAngle;
            // CorpseRagdoll.Start overrides (EFT 0.16.9.40743).
            joint.enablePreprocessing = false;
            joint.enableProjection = true;
            joint.massScale = parent.mass / child.mass;
            joint.connectedMassScale = 1f;
            Joints[index] = joint;
        }
        for (int index = 0; index < BodyCount; index++)
        {
            Rigidbody body = Bodies[index];
            body.transform.SetPositionAndRotation(positions[index], rotations[index]);
            body.maxDepenetrationVelocity = 4f;
            body.collisionDetectionMode = CollisionDetectionMode.Discrete;
        }
        Physics.SyncTransforms();
        foreach (Rigidbody body in Bodies)
        {
            body.ResetCenterOfMass();
            body.ResetInertiaTensor();
        }
    }

    /// <summary>Moves the whole rig vertically so its lowest collider point sits <paramref name="clearance"/> above <paramref name="height"/>.</summary>
    internal void Lift(float height, float clearance)
    {
        Physics.SyncTransforms();
        float lowest = float.MaxValue;
        foreach (List<Collider> colliders in Colliders)
            foreach (Collider collider in colliders) lowest = Mathf.Min(lowest, collider.bounds.min.y);
        Vector3 lift = Vector3.up * (height + clearance - lowest);
        foreach (Rigidbody body in Bodies) body.transform.position += lift;
        Physics.SyncTransforms();
    }

    /// <summary>EFT's DynamicsManager settings (ProjectSettings of the 0.16.9.40743 dump); new bodies take their defaults from these.</summary>
    internal static void ApplyEftPhysicsSettings()
    {
        Physics.gravity = new Vector3(0f, -9.81f, 0f);
        Physics.bounceThreshold = 2f;
        Physics.sleepThreshold = 0.005f;
        Physics.defaultContactOffset = 0.01f;
        Physics.defaultSolverIterations = 3;
        Physics.defaultSolverVelocityIterations = 1;
        Physics.defaultMaxAngularSpeed = 7f;
        Physics.defaultMaxDepenetrationVelocity = 10f;
        Physics.autoSyncTransforms = true;
        Physics.simulationMode = SimulationMode.Script;
    }

    internal static int IndexOf(string bodyName)
    {
        for (int index = 0; index < RagdollRigData.Bodies.Length; index++)
            if (RagdollRigData.Bodies[index].Name == bodyName) return index;
        throw new ArgumentException("Unknown ragdoll body " + bodyName);
    }

    internal static int JointOf(string childName)
    {
        int child = IndexOf(childName);
        for (int index = 0; index < JointCount; index++)
            if (JointChild[index] == child) return index;
        throw new ArgumentException("No joint on " + childName);
    }

    /// <summary>Bones point down their local -X axis: every child body sits at a negative local X offset from its parent.</summary>
    internal static Vector3 BoneDirection(Quaternion rotation) => rotation * Vector3.left;

    public void Dispose() => UnityEngine.Object.DestroyImmediate(Root);
}

/// <summary>
/// A death pose as joint rotations relative to the bind pose, in bind-pose world axes (+X right, +Y up, +Z forward),
/// solved into body poses by forward kinematics from the pelvis.
/// </summary>
internal sealed class RigPose
{
    internal readonly Quaternion[] Delta = new Quaternion[RagdollRig.BodyCount];
    internal Quaternion RootRotation = Quaternion.identity;

    internal RigPose()
    {
        for (int index = 0; index < Delta.Length; index++) Delta[index] = Quaternion.identity;
    }

    /// <summary>Flexes a hinge joint (elbow, knee) by <paramref name="degrees"/> about its bind hinge axis.</summary>
    internal RigPose Flex(string child, float degrees)
    {
        int joint = RagdollRig.JointOf(child);
        Delta[RagdollRig.JointChild[joint]] = Quaternion.AngleAxis(RagdollRig.FlexionSign[joint] * degrees, RagdollRig.BindHinge[joint]) *
            Delta[RagdollRig.JointChild[joint]];
        return this;
    }

    /// <summary>Rotates a body and everything below it about a bind-pose world axis at its joint.</summary>
    internal RigPose Rotate(string body, Vector3 axis, float degrees)
    {
        int index = RagdollRig.IndexOf(body);
        Delta[index] = Quaternion.AngleAxis(degrees, axis) * Delta[index];
        return this;
    }

    /// <summary>Body poses for this pose with the pelvis at <paramref name="pelvis"/>.</summary>
    internal void Solve(Vector3 pelvis, out Vector3[] positions, out Quaternion[] rotations)
    {
        int count = RagdollRig.BodyCount;
        positions = new Vector3[count];
        rotations = new Quaternion[count];
        for (int body = 0; body < count; body++)
        {
            int parent = RagdollRig.ParentOfBody[body];
            if (parent < 0)
            {
                rotations[body] = RootRotation * Delta[body] * RagdollRig.BindRotation[body];
                positions[body] = pelvis;
                continue;
            }
            Quaternion parentMotion = rotations[parent] * Quaternion.Inverse(RagdollRig.BindRotation[parent]);
            rotations[body] = parentMotion * Delta[body] * RagdollRig.BindRotation[body];
            positions[body] = positions[parent] + parentMotion * (RagdollRig.BindPosition[body] - RagdollRig.BindPosition[parent]);
        }
    }
}

/// <summary>One rig in a fresh production native scene: production snapshots, production joint capture, fixed 60 Hz steps.</summary>
internal sealed class RagdollRigSimulation : IDisposable
{
    internal const float StepSeconds = 1f / 60f;

    private readonly NativeScene _scene;
    private readonly Dictionary<ulong, int> _bodyByActor = new Dictionary<ulong, int>();
    internal readonly ulong[] Actors = new ulong[RagdollRig.BodyCount];
    internal readonly NativeApi.D6JointDesc[] JointDescs = new NativeApi.D6JointDesc[RagdollRig.JointCount];
    private readonly ulong[] _joints = new ulong[RagdollRig.JointCount];
    internal readonly Vector3[] Positions = new Vector3[RagdollRig.BodyCount];
    internal readonly Quaternion[] Rotations = new Quaternion[RagdollRig.BodyCount];
    internal readonly Vector3[] Velocities = new Vector3[RagdollRig.BodyCount];
    internal readonly Vector3[] AngularVelocities = new Vector3[RagdollRig.BodyCount];
    internal bool AllSleeping { get; private set; }

    /// <param name="included">Bodies that get an actor (probes); null for the whole rig. Joints need both of their bodies.</param>
    /// <param name="kinematicBodies">Bodies created kinematic (probes); null for a fully dynamic corpse.</param>
    /// <param name="adjust">Experiment hook applied to each captured D6 descriptor; null for the production descriptor.</param>
    /// <param name="solver">PhysX solver of the scene.</param>
    internal RagdollRigSimulation(NativeApi api, RagdollRig rig, IReadOnlyList<Collider> environment, JointLimitSource limits,
        Vector3 velocity, bool[] included = null, bool[] kinematicBodies = null, Vector3[] angularVelocities = null,
        Func<NativeApi.D6JointDesc, NativeApi.D6JointDesc> adjust = null, ExternalSolverType solver = ExternalSolverType.PGS)
    {
        NativeApi.UnitySceneSettings settings = NativeApi.UnitySceneSettings.Create();
        // EFT's Unity scene as the production bootstrap reads it in a raid: PGS, patch friction, CCD | PCM (LogOutput "flags=0x42").
        settings.SolverType = 0;
        settings.FrictionType = 0;
        settings.SceneFlags = 0x42;
        var options = new ExternalBackendOptions { DispatcherThreads = 0, EftBuild = "fixture", Solver = solver };
        _scene = new NativeScene(api, options, NativeApi.SceneDesc.Create(options, settings));
        try
        {
            if (environment != null && environment.Count > 0)
                _scene.CreateActor(ActorSnapshot.CaptureEnvironment(environment[0].transform.root, environment, false, RagdollRig.DeadbodyLayer));
            for (int body = 0; body < RagdollRig.BodyCount; body++)
            {
                if (included != null && !included[body]) continue;
                bool kinematic = kinematicBodies != null && kinematicBodies[body];
                ActorSnapshot snapshot = ActorSnapshot.CaptureBody(rig.Bodies[body], rig.Colliders[body], 1, kinematic,
                    RagdollRig.DeadbodyLayer, 1 << RagdollRig.EnvironmentLayer, ExternalCollisionProfile.DeadbodyAndEnvironment);
                if (!kinematic)
                {
                    snapshot.Body.LinearVelocity = new NativeApi.Vec3(velocity);
                    if (angularVelocities != null) snapshot.Body.AngularVelocity = new NativeApi.Vec3(angularVelocities[body]);
                }
                Actors[body] = _scene.CreateActor(snapshot).Handle;
                _bodyByActor[Actors[body]] = body;
                Positions[body] = rig.Bodies[body].position;
                Rotations[body] = rig.Bodies[body].rotation;
            }
            for (int joint = 0; joint < RagdollRig.JointCount; joint++)
            {
                int child = RagdollRig.JointChild[joint], parent = RagdollRig.JointParent[joint];
                if (Actors[child] == 0 || Actors[parent] == 0) continue;
                JointSnapshot snapshot = Capture(rig, joint, limits, Actors[child], Actors[parent]);
                if (adjust != null) snapshot.D6 = adjust(snapshot.D6);
                JointDescs[joint] = snapshot.D6;
                _joints[joint] = _scene.CreateJoint(snapshot);
            }
        }
        catch
        {
            _scene.Dispose();
            throw;
        }
    }

    /// <summary>The production snapshot of a rig joint for a limit source.</summary>
    internal static JointSnapshot Capture(RagdollRig rig, int joint, JointLimitSource limits, ulong childActor, ulong parentActor)
    {
        int child = RagdollRig.JointChild[joint], parent = RagdollRig.JointParent[joint];
        if (limits == JointLimitSource.Anatomy)
        {
            if (!HumanJointAnatomy.TryGet(RagdollRigData.Joints[joint].Child, RagdollRigData.Joints[joint].Parent, out AnatomicalJointLimits anatomy))
                throw new InvalidOperationException("No anatomical limits for " + RagdollRigData.Joints[joint].Child);
            return JointSnapshot.CaptureAnatomical(rig.Joints[joint], anatomy, childActor, parentActor);
        }
        Quaternion relative = limits == JointLimitSource.Bind
            ? Quaternion.Inverse(RagdollRig.BindRotation[parent]) * RagdollRig.BindRotation[child]
            : Quaternion.Inverse(rig.Bodies[parent].rotation) * rig.Bodies[child].rotation;
        return JointSnapshot.Capture(rig.Joints[joint], childActor, parentActor, relative);
    }

    /// <summary>
    /// Arms the production dying phase: every joint holds its current pose through <see cref="DyingPhase"/> residual drives,
    /// as AngularDriveExperiment does for a new corpse before its first step.
    /// </summary>
    internal void Hold(float strength, float seconds, uint seed)
    {
        List<NativeApi.AngularDriveCommand> commands = new List<NativeApi.AngularDriveCommand>(RagdollRig.JointCount);
        for (int joint = 0; joint < RagdollRig.JointCount; joint++)
        {
            if (_joints[joint] == 0 || !DyingPhase.TryGet(RagdollRigData.Joints[joint].Child, strength, seconds, seed, out DyingHold hold)) continue;
            int child = RagdollRig.JointChild[joint], parent = RagdollRig.JointParent[joint];
            commands.Add(new NativeApi.AngularDriveCommand
            {
                StructSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeApi.AngularDriveCommand>(), Joint = _joints[joint],
                ParentToChild = new NativeApi.Quat(Quaternion.Inverse(Rotations[parent]) * Rotations[child]),
                Stiffness = hold.Stiffness, Damping = hold.Damping, TorquePerRow = hold.Torque, Duration = hold.Seconds
            });
        }
        if (commands.Count > 0) _scene.SetAngularDrives(commands.ToArray());
    }

    internal void Impulse(int body, Vector3 impulse, Vector3 point)
    {
        _scene.ApplyForce(new NativeApi.ForceCommand
        {
            StructSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeApi.ForceCommand>(),
            Operation = 2, Actor = Actors[body], Force = new NativeApi.Vec3(impulse), Position = new NativeApi.Vec3(point),
            Mode = 1, Wake = 1
        });
    }

    internal void Step()
    {
        NativeApi.BodyState[] states = _scene.Step(StepSeconds, 1, out _, out _, out _);
        bool sleeping = true;
        foreach (NativeApi.BodyState state in states)
        {
            if (!_bodyByActor.TryGetValue(state.Actor, out int body)) continue;
            Positions[body] = state.Pose.Position.ToUnity();
            Rotations[body] = state.Pose.Rotation.ToUnity();
            Velocities[body] = state.LinearVelocity.ToUnity();
            AngularVelocities[body] = state.AngularVelocity.ToUnity();
            sleeping &= state.Sleeping != 0;
        }
        AllSleeping = sleeping;
    }

    public void Dispose() => _scene.Dispose();
}

/// <summary>Per-joint anatomical angles of one rig pose, in degrees.</summary>
internal struct JointAngles
{
    /// <summary>Hinge: flexion (negative = hyperextension). Ball: flexion of the bone forward from hanging straight down. Trunk: forward flexion.</summary>
    internal float Flexion;
    /// <summary>Hinge: deviation out of the hinge plane. Ball: abduction, the bone's angle out of the sagittal plane. Trunk: lateral bend.</summary>
    internal float Secondary;
    /// <summary>Rotation about the bone's long axis relative to the bind pose (Ball, Trunk); 0 for hinges.</summary>
    internal float Axial;
}

/// <summary>Anatomical and joint-frame measurements of a simulated rig.</summary>
internal static class RigMeasure
{
    internal static JointAngles Angles(int joint, Quaternion[] rotations)
    {
        int child = RagdollRig.JointChild[joint], parent = RagdollRig.JointParent[joint];
        Quaternion parentMotion = rotations[parent] * Quaternion.Inverse(RagdollRig.BindRotation[parent]);
        Quaternion childMotion = rotations[child] * Quaternion.Inverse(RagdollRig.BindRotation[child]);
        // The child's rotation relative to its parent, in bind-pose world axes; identity at bind.
        Quaternion delta = Quaternion.Inverse(parentMotion) * childMotion;
        JointAngles angles = default;
        switch (RagdollRig.Roles[joint])
        {
        case JointRole.Hinge:
        {
            Vector3 hinge = RagdollRig.BindHinge[joint];
            Vector3 parentBone = RagdollRig.BoneDirection(RagdollRig.BindRotation[parent]);
            Vector3 childBone = delta * RagdollRig.BoneDirection(RagdollRig.BindRotation[child]);
            Vector3 from = Vector3.ProjectOnPlane(parentBone, hinge), to = Vector3.ProjectOnPlane(childBone, hinge);
            angles.Flexion = RagdollRig.FlexionSign[joint] * Vector3.SignedAngle(from, to, hinge);
            angles.Secondary = Mathf.Abs(Mathf.Asin(Mathf.Clamp(Vector3.Dot(childBone.normalized, hinge), -1f, 1f)) * Mathf.Rad2Deg);
            break;
        }
        case JointRole.Ball:
        {
            Vector3 bone = delta * RagdollRig.BoneDirection(RagdollRig.BindRotation[child]);
            // Flexion in the sagittal plane from hanging straight down; abduction as the angle out of that plane, which stays
            // well defined when the limb points forward or up.
            bone.Normalize();
            angles.Flexion = Mathf.Atan2(bone.z, -bone.y) * Mathf.Rad2Deg;
            angles.Secondary = Mathf.Asin(Mathf.Clamp(bone.x * RagdollRig.Side[joint], -1f, 1f)) * Mathf.Rad2Deg;
            angles.Axial = TwistDegrees(delta, bone);
            break;
        }
        default:
        {
            delta.ToAngleAxis(out float angle, out Vector3 axis);
            if (angle > 180f) angle -= 360f;
            Vector3 rotation = axis * angle;
            if (float.IsNaN(rotation.x)) rotation = Vector3.zero;
            angles.Flexion = rotation.x;
            angles.Secondary = rotation.z;
            angles.Axial = rotation.y;
            break;
        }
        }
        return angles;
    }

    /// <summary>Signed rotation of <paramref name="rotation"/> about <paramref name="axis"/> (swing-twist decomposition), in degrees.</summary>
    internal static float TwistDegrees(Quaternion rotation, Vector3 axis)
    {
        axis.Normalize();
        float projection = rotation.x * axis.x + rotation.y * axis.y + rotation.z * axis.z;
        float w = rotation.w;
        if (w < 0f)
        {
            w = -w;
            projection = -projection;
        }
        return 2f * Mathf.Atan2(projection, w) * Mathf.Rad2Deg;
    }

    /// <summary>
    /// How far, in degrees, joint <paramref name="joint"/> sits outside the limits the native bridge configured from
    /// <paramref name="desc"/>, measured the way PhysX measures them (frame of the connected body in the child's joint frame).
    /// </summary>
    /// <param name="includeTwist">False measures the swing cone alone (path-independent reach of a ball joint's direction).</param>
    internal static float LimitViolation(in NativeApi.D6JointDesc desc, Quaternion childRotation, Quaternion parentRotation, bool includeTwist = true)
    {
        Quaternion childFrame = childRotation * desc.LocalPose0.Rotation.ToUnity();
        Quaternion parentFrame = parentRotation * desc.LocalPose1.Rotation.ToUnity();
        Quaternion relative = Quaternion.Inverse(childFrame) * parentFrame;
        if (relative.w < 0f) relative = new Quaternion(-relative.x, -relative.y, -relative.z, -relative.w);
        float twistLength = Mathf.Sqrt(relative.x * relative.x + relative.w * relative.w);
        Quaternion twist = twistLength > 1e-6f ? new Quaternion(relative.x / twistLength, 0f, 0f, relative.w / twistLength) : Quaternion.identity;
        Quaternion swing = relative * Quaternion.Inverse(twist);
        if (swing.w < 0f) swing = new Quaternion(-swing.x, -swing.y, -swing.z, -swing.w);
        float twistAngle = 2f * Mathf.Atan2(twist.x, twist.w);
        const float epsilon = 1e-4f;
        float lower = Mathf.Min(desc.TwistLower, desc.TwistUpper), upper = Mathf.Max(desc.TwistLower, desc.TwistUpper);
        float violation = !includeTwist ? 0f
            : upper - lower > epsilon ? Mathf.Max(0f, Mathf.Max(twistAngle - upper, lower - twistAngle)) : Mathf.Abs(twistAngle);
        float swingY = 4f * Mathf.Atan(swing.y / (1f + swing.w)), swingZ = 4f * Mathf.Atan(swing.z / (1f + swing.w));
        bool yLimited = desc.SwingY > epsilon, zLimited = desc.SwingZ > epsilon;
        if (!yLimited) violation = Mathf.Max(violation, Mathf.Abs(swingY));
        if (!zLimited) violation = Mathf.Max(violation, Mathf.Abs(swingZ));
        if (yLimited || zLimited)
        {
            // The bridge gives a cone with one locked axis a round cross-section of the limited axis.
            float coneY = yLimited ? desc.SwingY : desc.SwingZ, coneZ = zLimited ? desc.SwingZ : desc.SwingY;
            float y = yLimited ? swingY : 0f, z = zLimited ? swingZ : 0f;
            float tanY = Mathf.Tan(y * 0.25f) / Mathf.Tan(coneY * 0.25f), tanZ = Mathf.Tan(z * 0.25f) / Mathf.Tan(coneZ * 0.25f);
            float ellipse = Mathf.Sqrt(tanY * tanY + tanZ * tanZ);
            if (ellipse > 1f)
            {
                float swingAngle = Mathf.Sqrt(y * y + z * z);
                violation = Mathf.Max(violation, swingAngle - swingAngle / ellipse);
            }
        }
        return violation * Mathf.Rad2Deg;
    }

    /// <summary>Distance between the two anchor points of a joint, in metres.</summary>
    internal static float Separation(in NativeApi.D6JointDesc desc, Vector3 childPosition, Quaternion childRotation, Vector3 parentPosition, Quaternion parentRotation)
    {
        Vector3 childAnchor = childPosition + childRotation * desc.LocalPose0.Position.ToUnity();
        Vector3 parentAnchor = parentPosition + parentRotation * desc.LocalPose1.Position.ToUnity();
        return Vector3.Distance(childAnchor, parentAnchor);
    }
}
#endif
