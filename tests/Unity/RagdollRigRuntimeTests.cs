#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Rupture.PhysXBackend;
using Rupture.Ragdolls.External;
using UnityEngine;

/// <summary>
/// Measures EFT's human corpse ragdoll in the production native PhysX bridge: twist-sign and mass-scale probes against
/// Unity's own PhysX, then death scenarios (falls, shots, ledge, stairs) per rig configuration, with anatomical and
/// joint-frame metrics. Writes verification.json and summary.md next to the generated Unity project.
/// </summary>
[UnityEditor.InitializeOnLoad]
public static class RagdollRigRuntimeTests
{
    private const string SessionKey = "RagdollRigTests";
    private const float RunSeconds = 8f;
    private const float ShotImpulse = 20f;
    private static readonly List<string> Failures = new List<string>();
    private static int _checks;

    static RagdollRigRuntimeTests()
    {
        UnityEditor.EditorApplication.playModeStateChanged += state =>
        {
            if (state != UnityEditor.PlayModeStateChange.EnteredPlayMode || !UnityEditor.SessionState.GetBool(SessionKey, false)) return;
            UnityEditor.SessionState.SetBool(SessionKey, false);
            try
            {
                Execute();
                UnityEditor.EditorApplication.Exit(Failures.Count == 0 ? 0 : 1);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                UnityEditor.EditorApplication.Exit(1);
            }
        };
    }

    public static void RunBatch()
    {
        UnityEditor.SessionState.SetBool(SessionKey, true);
        UnityEditor.EditorApplication.EnterPlaymode();
    }

    #region Configurations and scenarios

    /// <summary>A rig variant: where its joint limits come from, plus optional changes to the captured Unity rig.</summary>
    private sealed class RigConfig
    {
        internal string Name;
        internal string Description;
        internal JointLimitSource Limits;
        /// <summary>Solver position and velocity iterations per body; 0 keeps EFT's 3 and 1.</summary>
        internal int PositionIterations, VelocityIterations;
        internal ExternalSolverType Solver;
        /// <summary>Experiment applied to each captured joint descriptor; null runs the production descriptor.</summary>
        internal Func<NativeApi.D6JointDesc, NativeApi.D6JointDesc> Adjust;
        /// <summary><see cref="DyingPhase"/> strength and seconds; strength 0 runs without the dying phase.</summary>
        internal float DyingStrength, DyingSeconds;
    }

    private enum Ground
    {
        Flat,
        Ledge,
        Stairs
    }

    private sealed class Scenario
    {
        internal string Name;
        internal string Description;
        internal Func<RigPose> Pose;
        internal Vector3 Pelvis;
        internal float Clearance = 0.01f;
        internal float GroundHeight;
        internal Vector3 Velocity;
        internal Ground Ground;
        internal string ImpulseBody;
        internal Vector3 Impulse;
    }

    private static readonly RigConfig[] Configs =
    {
        new RigConfig { Name = "eft-capture", Limits = JointLimitSource.Capture,
            Description = "Rupture before the anatomy table: EFT joint values, limits centred on the death pose, EFT's mass scales and 3/1 iterations" },
        new RigConfig { Name = "limits-only", Limits = JointLimitSource.Anatomy, PositionIterations = 8, VelocityIterations = 2, Adjust = Tone(0f, 0f, 0.6f), Solver = ExternalSolverType.TGS,
            Description = "HumanJointAnatomy limits without tone or dying phase, TGS 8/2 (a sack of meat)" },
        new RigConfig { Name = "tone-2-32", Limits = JointLimitSource.Anatomy, PositionIterations = 8, VelocityIterations = 2, Adjust = Tone(2f, 32f, 0.75f, 1f, 0f), Solver = ExternalSolverType.TGS,
            Description = "the first default tone 2 / 32 / 0.75 / 1, constant, no dying phase, TGS" },
        new RigConfig { Name = "tone-5-32", Limits = JointLimitSource.Anatomy, PositionIterations = 8, VelocityIterations = 2, Adjust = Tone(5f, 32f, 0.5f, 1.5f, 0f), Solver = ExternalSolverType.TGS,
            Description = "tone 5 / 32 / 0.5 / 1.5 (in-raid test values), constant, no dying phase, TGS" },
        new RigConfig { Name = "tone-only", Limits = JointLimitSource.Anatomy, PositionIterations = 8, VelocityIterations = 2, Solver = ExternalSolverType.TGS,
            Description = "production tone (4 / 32 / 0.6 / 1.25, pull fading over 2 s) without the dying phase, TGS" },
        new RigConfig { Name = "production", Limits = JointLimitSource.Anatomy, PositionIterations = 8, VelocityIterations = 2, Solver = ExternalSolverType.TGS,
            DyingStrength = DyingPhase.DefaultStrength, DyingSeconds = DyingPhase.DefaultSeconds,
            Description = "production joints, tone and dying phase on TGS" },
        new RigConfig { Name = "production-pgs", Limits = JointLimitSource.Anatomy, PositionIterations = 8, VelocityIterations = 2,
            DyingStrength = DyingPhase.DefaultStrength, DyingSeconds = DyingPhase.DefaultSeconds,
            Description = "the same on PGS, the non-default PhysX Solver setting" },
        new RigConfig { Name = "dying-0.9s", Limits = JointLimitSource.Anatomy, PositionIterations = 8, VelocityIterations = 2, Solver = ExternalSolverType.TGS,
            DyingStrength = DyingPhase.DefaultStrength, DyingSeconds = 0.9f,
            Description = "production with the dying phase stretched to 0.9 s" },
        new RigConfig { Name = "dying-1.5x", Limits = JointLimitSource.Anatomy, PositionIterations = 8, VelocityIterations = 2, Solver = ExternalSolverType.TGS,
            DyingStrength = 1.5f, DyingSeconds = DyingPhase.DefaultSeconds,
            Description = "production with the dying phase at 1.5x strength" },
        new RigConfig { Name = "tone-5-32-fade2", Limits = JointLimitSource.Anatomy, PositionIterations = 8, VelocityIterations = 2, Adjust = Tone(5f, 32f, 0.5f, 1.5f, 2f), Solver = ExternalSolverType.TGS,
            DyingStrength = DyingPhase.DefaultStrength, DyingSeconds = DyingPhase.DefaultSeconds,
            Description = "production dying phase with tone 5 / 32 / 0.5 / 1.5 fading over 2 s" },
    };

    /// <summary>
    /// Replaces the anatomical joints' tone: frequencies in rad/s, onset as a fraction of the way to a limit, seconds over which
    /// the pull fades out (0 = constant).
    /// </summary>
    private static Func<NativeApi.D6JointDesc, NativeApi.D6JointDesc> Tone(float tone, float endFeel, float onset, float damping = 1f, float fade = 0f) => desc =>
    {
        desc.ToneFrequency = tone;
        desc.EndFeelFrequency = endFeel;
        desc.EndFeelOnset = onset;
        desc.ToneDampingRatio = damping;
        desc.ToneFadeSeconds = fade;
        return desc;
    };

    /// <summary>Running with a rifle: trunk and head forward, shoulders and elbows raised and bent, hips and knees bent.</summary>
    private static RigPose RiflePose() => new RigPose()
        .Rotate("Base HumanSpine2", Vector3.right, 10f)
        .Rotate("Base HumanHead", Vector3.right, 10f)
        .Rotate("Base HumanLUpperarm", Vector3.left, 30f)
        .Rotate("Base HumanRUpperarm", Vector3.left, 30f)
        .Flex("Base HumanLForearm1", 40f)
        .Flex("Base HumanRForearm1", 40f)
        .Rotate("Base HumanLThigh1", Vector3.left, 25f)
        .Rotate("Base HumanRThigh1", Vector3.left, 10f)
        .Flex("Base HumanLCalf", 35f)
        .Flex("Base HumanRCalf", 20f);

    /// <summary>
    /// Weapon up, ready to fire: staggered stance with the left foot forward, knees soft, trunk leaning into the weapon, both
    /// upper arms forward and elbows bent, the trigger arm out to the side.
    /// </summary>
    private static RigPose ReadyPose() => new RigPose()
        .Rotate("Base HumanSpine2", Vector3.right, 12f)
        .Rotate("Base HumanHead", Vector3.right, 5f)
        .Rotate("Base HumanLUpperarm", Vector3.left, 60f)
        .Rotate("Base HumanRUpperarm", Vector3.left, 45f).Rotate("Base HumanRUpperarm", Vector3.forward, 25f)
        .Flex("Base HumanLForearm1", 70f)
        .Flex("Base HumanRForearm1", 95f)
        .Rotate("Base HumanLThigh1", Vector3.left, 25f)
        .Rotate("Base HumanRThigh1", Vector3.left, 5f)
        .Flex("Base HumanLCalf", 30f)
        .Flex("Base HumanRCalf", 20f);

    private static readonly Scenario[] Scenarios =
    {
        new Scenario { Name = "ready-headshot", Description = "weapon-ready stance, 6 N·s to the head from the front", Pose = ReadyPose,
            ImpulseBody = "Base HumanHead", Impulse = new Vector3(0f, 0f, -6f) },
        new Scenario { Name = "ready-chest", Description = "weapon-ready stance, 8 N·s to the upper chest from the front", Pose = ReadyPose,
            ImpulseBody = "Base HumanSpine3", Impulse = new Vector3(0f, 0f, -8f) },
        new Scenario { Name = "collapse", Description = "standing bind pose, no velocity", Pose = () => new RigPose() },
        new Scenario { Name = "run-forward", Description = "rifle pose, 2 m/s forward (EFT's corpse velocity clamp)", Pose = RiflePose,
            Velocity = new Vector3(0f, 0f, 2f) },
        new Scenario { Name = "headshot", Description = "standing bind pose, 20 N·s to the head from the front", Pose = () => new RigPose(),
            ImpulseBody = "Base HumanHead", Impulse = new Vector3(0f, 0f, -ShotImpulse) },
        new Scenario { Name = "chest-run", Description = "rifle pose at 2 m/s forward, 20 N·s to the upper chest from the front", Pose = RiflePose,
            Velocity = new Vector3(0f, 0f, 2f), ImpulseBody = "Base HumanSpine3", Impulse = new Vector3(0f, 0f, -ShotImpulse) },
        new Scenario { Name = "leg-shot", Description = "standing bind pose, 20 N·s to the right thigh from the front", Pose = () => new RigPose(),
            ImpulseBody = "Base HumanRThigh1", Impulse = new Vector3(0f, 0f, -ShotImpulse) },
        new Scenario { Name = "ledge", Description = "prone with the pelvis at the edge of a 1 m ledge, upper body overhanging", Ground = Ground.Ledge,
            Pose = () => new RigPose { RootRotation = Quaternion.AngleAxis(90f, Vector3.right) }, Pelvis = new Vector3(0f, 0f, -0.3f),
            GroundHeight = 1f, Clearance = 0.02f },
        new Scenario { Name = "stairs", Description = "rifle pose at 2 m/s forward at the top of a flight of stairs", Ground = Ground.Stairs, Pose = RiflePose,
            Pelvis = new Vector3(0f, 0f, -0.2f), GroundHeight = 1.6f, Velocity = new Vector3(0f, 0f, 2f) },
        new Scenario { Name = "supine-drop", Description = "lying on the back, dropped from 0.3 m", Clearance = 0.3f,
            Pose = () => new RigPose { RootRotation = Quaternion.AngleAxis(-90f, Vector3.right) } },
        new Scenario { Name = "crouch-collapse", Description = "standing with soft knees and hips (an idle animation pose), no velocity", Pose = () => new RigPose()
            .Rotate("Base HumanLThigh1", Vector3.left, 20f).Rotate("Base HumanRThigh1", Vector3.left, 20f)
            .Flex("Base HumanLCalf", 25f).Flex("Base HumanRCalf", 25f) },
        new Scenario { Name = "kneel", Description = "kneeling upright, thighs vertical, shins on the ground, released at rest", Pose = KneelPose },
        new Scenario { Name = "kneel-lean", Description = "kneeling with the trunk leaning 45° forward, released at rest", Pose = () => KneelPose()
            .Rotate("Base HumanSpine2", Vector3.right, 45f) },
        new Scenario { Name = "kneel-fold", Description = "landed on the knees after a vertical drop: knees deeply flexed, trunk pitched 40° forward, released at rest",
            Pose = () => new RigPose { RootRotation = Quaternion.AngleAxis(40f, Vector3.right) }.Flex("Base HumanLCalf", 105f).Flex("Base HumanRCalf", 105f)
                .Rotate("Base HumanLUpperarm", Vector3.right, 30f).Rotate("Base HumanRUpperarm", Vector3.right, 30f) }
    };

    private const int SweepCount = 64;

    /// <summary>
    /// Standing deaths around the weapon-ready stance with seeded variations (stagger, stance width, knees, trunk, arms), a
    /// small downward or forward drift and a rifle-sized lethal impulse to the head or chest, mostly from the front.
    /// </summary>
    private static Scenario[] SweepScenarios()
    {
        System.Random random = new System.Random(1234);
        float Range(float min, float max) => min + (float)random.NextDouble() * (max - min);
        Scenario[] scenarios = new Scenario[SweepCount];
        for (int index = 0; index < SweepCount; index++)
        {
            float leftHip = Range(5f, 35f), rightHip = Range(-5f, 20f), leftKnee = Range(5f, 45f), rightKnee = Range(5f, 40f);
            float leftWidth = Range(-4f, 8f), rightWidth = Range(-4f, 8f);
            float trunk = Range(0f, 25f), head = Range(-10f, 20f), leftArm = Range(35f, 75f), rightArm = Range(25f, 65f);
            float trigger = Range(0f, 40f), leftElbow = Range(50f, 100f), rightElbow = Range(60f, 120f);
            bool chest = random.NextDouble() < 0.5;
            float shot = Range(3f, 10f), shotDirection = random.NextDouble() < 0.7 ? -1f : 1f;
            Vector3 drift = new Vector3(Range(-0.3f, 0.3f), Range(-1f, 0f), Range(-0.3f, 0.6f));
            scenarios[index] = new Scenario
            {
                Name = "stance-" + index,
                Pose = () => new RigPose()
                    .Rotate("Base HumanSpine2", Vector3.right, trunk).Rotate("Base HumanHead", Vector3.right, head)
                    .Rotate("Base HumanLUpperarm", Vector3.left, leftArm)
                    .Rotate("Base HumanRUpperarm", Vector3.left, rightArm).Rotate("Base HumanRUpperarm", Vector3.forward, trigger)
                    .Flex("Base HumanLForearm1", leftElbow).Flex("Base HumanRForearm1", rightElbow)
                    .Rotate("Base HumanLThigh1", Vector3.back, leftWidth).Rotate("Base HumanRThigh1", Vector3.forward, rightWidth)
                    .Rotate("Base HumanLThigh1", Vector3.left, leftHip).Rotate("Base HumanRThigh1", Vector3.left, rightHip)
                    .Flex("Base HumanLCalf", leftKnee).Flex("Base HumanRCalf", rightKnee),
                Velocity = drift,
                ImpulseBody = chest ? "Base HumanSpine3" : "Base HumanHead",
                Impulse = new Vector3(0f, 0f, shotDirection * shot)
            };
        }
        return scenarios;
    }

    /// <summary>Kneeling upright: thighs vertical, knees flexed to about 90°, shins back along the ground.</summary>
    private static RigPose KneelPose() => new RigPose()
        .Rotate("Base HumanLThigh1", Vector3.right, KneelThighCorrection).Rotate("Base HumanRThigh1", Vector3.right, KneelThighCorrection)
        .Flex("Base HumanLCalf", 58f).Flex("Base HumanRCalf", 58f);

    /// <summary>Rotation that brings the bind thighs to vertical (bind hip flexion, measured by the fixture).</summary>
    private const float KneelThighCorrection = 0f;

    #endregion

    #region Execution

    private static void Execute()
    {
        RagdollRig.ApplyEftPhysicsSettings();
        StringBuilder json = new StringBuilder(1 << 16);
        StringBuilder summary = new StringBuilder(1 << 14);
        using (NativeApi api = new NativeApi(Path.Combine(Application.dataPath, "Plugins/x86_64"), false))
        {
            CheckRigData();
            json.Append("{\"eftBuild\":\"0.16.9.40743\",\"stepSeconds\":").Append(F(RagdollRigSimulation.StepSeconds))
                .Append(",\"runSeconds\":").Append(F(RunSeconds)).Append(",\"probes\":{");
            summary.Append("# Ragdoll rig fixture report\n\n");
            TwistProbes(api, json, summary);
            json.Append(',');
            MassScaleProbe(api, json, summary);
            json.Append(',');
            AnatomyReach(json, summary);
            json.Append("},\"runs\":[");
            summary.Append("## Configurations\n\n");
            foreach (RigConfig config in Configs) summary.Append("- `").Append(config.Name).Append("`: ").Append(config.Description).Append(".\n");
            List<RunResult> results = new List<RunResult>();
            StringBuilder scenarios = new StringBuilder(1 << 14);
            foreach (Scenario scenario in Scenarios)
            {
                scenarios.Append("\n## ").Append(scenario.Name).Append("\n\n").Append(scenario.Description).Append(".\n\n");
                AppendRunHeader(scenarios);
                foreach (RigConfig config in Configs)
                {
                    RunResult result = Run(api, scenario, config);
                    if (results.Count > 0) json.Append(',');
                    results.Add(result);
                    result.WriteJson(json);
                    result.WriteSummary(scenarios);
                }
            }
            AppendTotals(summary, results);
            StringBuilder sweep = new StringBuilder(1 << 14);
            StanceSweep(api, summary, sweep);
            summary.Append(scenarios);
            json.Append(']').Append(sweep).Append(",\"checks\":").Append(_checks).Append(",\"failures\":[");
            for (int index = 0; index < Failures.Count; index++)
                json.Append(index == 0 ? "" : ",").Append('"').Append(Escape(Failures[index])).Append('"');
            json.Append("],\"passed\":").Append(Failures.Count == 0 ? "true" : "false").Append('}');
        }
        string project = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        File.WriteAllText(Path.Combine(project, "summary.md"), summary.ToString());
        File.WriteAllText(Path.Combine(project, "verification.json"), json.ToString());
    }

    private static void Check(bool condition, string name)
    {
        _checks++;
        if (condition) return;
        Failures.Add(name);
        Debug.LogError("FAIL: " + name);
    }

    private static void CheckRigData()
    {
        float mass = 0f;
        foreach (RagdollRigData.Body body in RagdollRigData.Bodies) mass += body.Mass;
        Check(RagdollRigData.Bodies.Length == 12 && RagdollRigData.Joints.Length == 11 && RagdollRigData.Shapes.Length == 27,
            "rig data has 12 bodies, 11 joints and 27 corpse colliders");
        Check(Mathf.Abs(mass - 75.125f) < 0.001f, "rig data totals 75.125 kg");
        foreach (RagdollRigData.Body body in RagdollRigData.Bodies)
            Check(HumanJointAnatomy.TryGetBindRotation(body.Name, out Quaternion bind) && Mathf.Abs(Quaternion.Dot(bind, body.Rotation)) > 0.99999f,
                "HumanJointAnatomy bind rotation matches the prefab: " + body.Name);
        foreach (RagdollRigData.Joint joint in RagdollRigData.Joints)
            Check(HumanJointAnatomy.TryGet(joint.Child, joint.Parent, out _), "HumanJointAnatomy covers " + joint.Child);
    }

    #endregion

    #region Probes

    /// <summary>
    /// Spins each joint's child about the joint's twist axis, both ways, with the parent held, and reports where it stops,
    /// in the production bridge and in Unity's PhysX. The KB rule predicts +θ stops at -lowTwist and -θ at -highTwist.
    /// </summary>
    private static void TwistProbes(NativeApi api, StringBuilder json, StringBuilder summary)
    {
        summary.Append("## Twist limit probe\n\nChild spun at 4 rad/s about the joint's twist axis through its anchor, parent held; angle where the limit ")
            .Append("stopped it, relative to bind, and the largest speed it bounced back with (rad/s). Hinges also list the anatomical flexion range ")
            .Append("(bridge) the stops give.\n\n")
            .Append("| joint | predicted +θ / -θ | bridge +θ / -θ | Unity +θ / -θ | bridge rebound | Unity rebound | anatomical flexion range |\n")
            .Append("|---|---|---|---|---|---|---|\n");
        json.Append("\"twist\":[");
        int ruleMatches = 0, parityMatches = 0;
        for (int joint = 0; joint < RagdollRig.JointCount; joint++)
        {
            RagdollRigData.Joint data = RagdollRigData.Joints[joint];
            float expectedPlus = -data.LowTwist, expectedMinus = -data.HighTwist;
            ProbeStop bridgeUp = BridgeTwistStop(api, joint, 1f), bridgeDown = BridgeTwistStop(api, joint, -1f);
            ProbeStop unityUp = UnityTwistStop(joint, 1f), unityDown = UnityTwistStop(joint, -1f);
            float bridgePlus = bridgeUp.Angle, bridgeMinus = bridgeDown.Angle, unityPlus = unityUp.Angle, unityMinus = unityDown.Angle;
            float flexionPlus = bridgeUp.Flexion, flexionMinus = bridgeDown.Flexion;
            float bridgeRebound = Mathf.Max(bridgeUp.Rebound, bridgeDown.Rebound), unityRebound = Mathf.Max(unityUp.Rebound, unityDown.Rebound);
            bool hinge = RagdollRig.Roles[joint] == JointRole.Hinge;
            bool rule = Mathf.Abs(bridgePlus - expectedPlus) < 5f && Mathf.Abs(bridgeMinus - expectedMinus) < 5f;
            bool parity = Mathf.Abs(bridgePlus - unityPlus) < 5f && Mathf.Abs(bridgeMinus - unityMinus) < 5f;
            if (rule) ruleMatches++;
            if (parity) parityMatches++;
            Check(!float.IsNaN(bridgePlus) && !float.IsNaN(bridgeMinus), "twist probe stays finite: " + data.Child);
            json.Append(joint == 0 ? "" : ",").Append("{\"joint\":\"").Append(data.Child).Append("\",\"predictedPlus\":").Append(F(expectedPlus))
                .Append(",\"predictedMinus\":").Append(F(expectedMinus)).Append(",\"bridgePlus\":").Append(F(bridgePlus))
                .Append(",\"bridgeMinus\":").Append(F(bridgeMinus)).Append(",\"unityPlus\":").Append(F(unityPlus))
                .Append(",\"unityMinus\":").Append(F(unityMinus)).Append(",\"matchesRule\":").Append(rule ? "true" : "false")
                .Append(",\"bridgeMatchesUnity\":").Append(parity ? "true" : "false")
                .Append(",\"bridgeRebound\":").Append(F(bridgeRebound)).Append(",\"unityRebound\":").Append(F(unityRebound));
            if (hinge)
                json.Append(",\"anatomicalFlexionMin\":").Append(F(Mathf.Min(flexionPlus, flexionMinus)))
                    .Append(",\"anatomicalFlexionMax\":").Append(F(Mathf.Max(flexionPlus, flexionMinus)));
            json.Append('}');
            summary.Append("| ").Append(Short(data.Child)).Append(" | ").Append(F0(expectedPlus)).Append(" / ").Append(F0(expectedMinus))
                .Append(" | ").Append(F0(bridgePlus)).Append(" / ").Append(F0(bridgeMinus))
                .Append(" | ").Append(F0(unityPlus)).Append(" / ").Append(F0(unityMinus))
                .Append(" | ").Append(bridgeRebound.ToString("0.00", CultureInfo.InvariantCulture))
                .Append(" | ").Append(unityRebound.ToString("0.00", CultureInfo.InvariantCulture))
                .Append(" | ").Append(hinge ? F0(Mathf.Min(flexionPlus, flexionMinus)) + " to " + F0(Mathf.Max(flexionPlus, flexionMinus)) : "").Append(" |\n");
        }
        json.Append("],\"twistRuleMatches\":").Append(ruleMatches).Append(",\"twistParityMatches\":").Append(parityMatches);
        summary.Append("\nRule matches: ").Append(ruleMatches).Append('/').Append(RagdollRig.JointCount)
            .Append("; bridge matches Unity: ").Append(parityMatches).Append('/').Append(RagdollRig.JointCount).Append(".\n\n");
    }

    private const float ProbeSpeed = 4f;
    private const int ProbeSteps = 90;

    /// <summary>Where a twist probe stopped and how much of its speed came back off the limit.</summary>
    private struct ProbeStop
    {
        internal float Angle, Flexion, Rebound;
    }

    /// <summary>
    /// Tracks a spinning probe: the stop is the first step whose hinge speed falls under a quarter of the probe speed
    /// (the limit took the motion); the rebound is the largest speed back off that limit afterwards, in rad/s.
    /// </summary>
    private sealed class ProbeTracker
    {
        private readonly int _joint;
        private readonly float _direction;
        private bool _stopped;
        internal ProbeStop Result;

        internal ProbeTracker(int joint, float direction)
        {
            _joint = joint;
            _direction = direction;
        }

        internal void Sample(Quaternion childRotation, Quaternion parentRotation, Vector3 childSpin, Vector3 parentSpin, Quaternion[] rotations)
        {
            float speed = Vector3.Dot(childSpin - parentSpin, RagdollRig.BindHinge[_joint]) * _direction;
            if (!_stopped)
            {
                Result.Angle = ChildTwist(_joint, childRotation, parentRotation);
                if (rotations != null) Result.Flexion = RigMeasure.Angles(_joint, rotations).Flexion;
                _stopped = speed < ProbeSpeed * 0.25f;
                return;
            }
            Result.Rebound = Mathf.Max(Result.Rebound, -speed);
        }
    }

    private static ProbeStop BridgeTwistStop(NativeApi api, int joint, float direction)
    {
        int child = RagdollRig.JointChild[joint], parent = RagdollRig.JointParent[joint];
        RagdollRig.ApplyEftPhysicsSettings();
        new RigPose().Solve(RagdollRig.BindPosition[0] + Vector3.up * 3f, out Vector3[] positions, out Quaternion[] rotations);
        using (RagdollRig rig = new RagdollRig(positions, rotations))
        {
            rig.Bodies[child].useGravity = false;
            bool[] included = new bool[RagdollRig.BodyCount], kinematic = new bool[RagdollRig.BodyCount];
            included[child] = included[parent] = kinematic[parent] = true;
            Vector3[] spin = new Vector3[RagdollRig.BodyCount];
            spin[child] = RagdollRig.BindHinge[joint] * (ProbeSpeed * direction);
            Vector3 orbit = AnchorOrbit(rig.Bodies[child], spin[child]);
            ProbeTracker tracker = new ProbeTracker(joint, direction);
            using (RagdollRigSimulation simulation = new RagdollRigSimulation(api, rig, null, JointLimitSource.Bind, orbit, included, kinematic, spin))
            {
                for (int step = 0; step < ProbeSteps; step++)
                {
                    simulation.Step();
                    tracker.Sample(simulation.Rotations[child], simulation.Rotations[parent], simulation.AngularVelocities[child],
                        Vector3.zero, simulation.Rotations);
                }
            }
            return tracker.Result;
        }
    }

    private static ProbeStop UnityTwistStop(int joint, float direction)
    {
        int child = RagdollRig.JointChild[joint], parent = RagdollRig.JointParent[joint];
        new RigPose().Solve(RagdollRig.BindPosition[0] + Vector3.up * 3f, out Vector3[] positions, out Quaternion[] rotations);
        using (RagdollRig rig = new RagdollRig(positions, rotations))
        {
            for (int other = 0; other < RagdollRig.JointCount; other++)
                if (other != joint) UnityEngine.Object.DestroyImmediate(rig.Joints[other]);
            for (int body = 0; body < RagdollRig.BodyCount; body++)
                if (body != child && body != parent) rig.Bodies[body].gameObject.SetActive(false);
            Rigidbody moving = rig.Bodies[child];
            moving.isKinematic = false;
            moving.useGravity = false;
            moving.angularVelocity = RagdollRig.BindHinge[joint] * (ProbeSpeed * direction);
            moving.velocity = AnchorOrbit(moving, moving.angularVelocity);
            ProbeTracker tracker = new ProbeTracker(joint, direction);
            for (int step = 0; step < ProbeSteps; step++)
            {
                Physics.Simulate(RagdollRigSimulation.StepSeconds);
                tracker.Sample(moving.rotation, rig.Bodies[parent].rotation, moving.angularVelocity, Vector3.zero, null);
            }
            return tracker.Result;
        }
    }

    /// <summary>Centre-of-mass velocity of a body spinning at <paramref name="spin"/> about its own origin (the joint anchor).</summary>
    private static Vector3 AnchorOrbit(Rigidbody body, Vector3 spin)
    {
        Physics.SyncTransforms();
        return Vector3.Cross(spin, body.worldCenterOfMass - body.position);
    }

    /// <summary>Rotation of the child relative to its parent about the joint's bind twist axis, from the bind pose.</summary>
    private static float ChildTwist(int joint, Quaternion childRotation, Quaternion parentRotation)
    {
        int child = RagdollRig.JointChild[joint], parent = RagdollRig.JointParent[joint];
        Quaternion parentMotion = parentRotation * Quaternion.Inverse(RagdollRig.BindRotation[parent]);
        Quaternion childMotion = childRotation * Quaternion.Inverse(RagdollRig.BindRotation[child]);
        return RigMeasure.TwistDegrees(Quaternion.Inverse(parentMotion) * childMotion, RagdollRig.BindHinge[joint]);
    }

    /// <summary>
    /// A 1 kg body moving at 1 m/s into a locked joint with a 10 kg body. The common velocity after one well-converged step
    /// shows how each engine applies Joint.massScale: 0.091 unscaled, 0.0099 if it scales the inverse mass, 0.5 if the mass.
    /// </summary>
    private static void MassScaleProbe(NativeApi api, StringBuilder json, StringBuilder summary)
    {
        summary.Append("## Joint.massScale probe\n\n1 kg body at 1 m/s locked to a resting 10 kg body; common velocity after one step ")
            .Append("(0.091 = no scaling, 0.0099 = scale multiplies the inverse mass, 0.5 = scale multiplies the mass).\n\n")
            .Append("| massScale on the 1 kg body | bridge | Unity |\n|---|---|---|\n");
        json.Append("\"massScale\":[");
        float[] scales = { 1f, 10f };
        for (int index = 0; index < scales.Length; index++)
        {
            float bridge = MassScaleVelocity(api, scales[index]);
            float unity = MassScaleVelocity(null, scales[index]);
            Check(!float.IsNaN(bridge) && !float.IsNaN(unity), "mass scale probe stays finite at scale " + scales[index]);
            json.Append(index == 0 ? "" : ",").Append("{\"scale\":").Append(F(scales[index])).Append(",\"bridge\":").Append(F(bridge))
                .Append(",\"unity\":").Append(F(unity)).Append('}');
            summary.Append("| ").Append(F(scales[index])).Append(" | ").Append(bridge.ToString("0.0000", CultureInfo.InvariantCulture))
                .Append(" | ").Append(unity.ToString("0.0000", CultureInfo.InvariantCulture)).Append(" |\n");
        }
        json.Append(']');
    }

    /// <param name="api">Production bridge, or null to run the same pair in Unity's PhysX.</param>
    private static float MassScaleVelocity(NativeApi api, float scale)
    {
        GameObject root = new GameObject("mass scale probe");
        try
        {
            Rigidbody light = Sphere(root, "light", Vector3.zero, 1f), heavy = Sphere(root, "heavy", new Vector3(0.5f, 0f, 0f), 10f);
            CharacterJoint joint = light.gameObject.AddComponent<CharacterJoint>();
            joint.autoConfigureConnectedAnchor = false;
            joint.connectedBody = heavy;
            joint.anchor = new Vector3(0.25f, 0f, 0f);
            joint.connectedAnchor = new Vector3(-0.25f, 0f, 0f);
            joint.lowTwistLimit = joint.highTwistLimit = joint.swing1Limit = joint.swing2Limit = new SoftJointLimit();
            joint.massScale = scale;
            joint.connectedMassScale = 1f;
            Physics.SyncTransforms();
            if (api == null)
            {
                light.isKinematic = heavy.isKinematic = false;
                light.velocity = Vector3.right;
                Physics.Simulate(RagdollRigSimulation.StepSeconds);
                return heavy.velocity.x;
            }
            NativeApi.UnitySceneSettings settings = NativeApi.UnitySceneSettings.Create();
            settings.SceneFlags = 0x42;
            var options = new Rupture.Ragdolls.External.ExternalBackendOptions { EftBuild = "fixture" };
            using (NativeScene scene = new NativeScene(api, options, NativeApi.SceneDesc.Create(options, settings)))
            {
                ActorSnapshot lightSnapshot = ActorSnapshot.CaptureBody(light, new[] { light.GetComponent<Collider>() }, 1, false, 23, 1,
                    Rupture.Ragdolls.External.ExternalCollisionProfile.EnvironmentOnly);
                lightSnapshot.Body.LinearVelocity = new NativeApi.Vec3(Vector3.right);
                ulong lightActor = scene.CreateActor(lightSnapshot).Handle;
                ulong heavyActor = scene.CreateActor(ActorSnapshot.CaptureBody(heavy, new[] { heavy.GetComponent<Collider>() }, 1, false, 23, 1,
                    Rupture.Ragdolls.External.ExternalCollisionProfile.EnvironmentOnly)).Handle;
                scene.CreateJoint(JointSnapshot.Capture(joint, lightActor, heavyActor));
                foreach (NativeApi.BodyState state in scene.Step(RagdollRigSimulation.StepSeconds, 1, out _, out _, out _))
                    if (state.Actor == heavyActor) return state.LinearVelocity.X;
                return float.NaN;
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(root);
        }
    }

    private static Rigidbody Sphere(GameObject root, string name, Vector3 position, float mass)
    {
        GameObject sphere = new GameObject(name);
        sphere.transform.SetParent(root.transform, false);
        sphere.transform.localPosition = position;
        sphere.AddComponent<SphereCollider>().radius = 0.1f;
        Rigidbody body = sphere.AddComponent<Rigidbody>();
        body.mass = mass;
        body.useGravity = false;
        body.isKinematic = true;
        body.solverIterations = 60;
        body.solverVelocityIterations = 30;
        body.drag = body.angularDrag = 0f;
        return body;
    }

    /// <summary>One anatomical motion of a joint: the child's rotation from bind for a motion angle, and how to read the result.</summary>
    private struct Motion
    {
        internal string Name;
        internal Func<float, Quaternion> Rotation;
        internal float SpecMin, SpecMax;
        internal bool Exact, SwingOnly;
    }

    /// <summary>
    /// Sweeps every joint through its anatomical motions with the parent at bind and records where the production
    /// <see cref="JointSnapshot.CaptureAnatomical"/> descriptor starts to violate its limits. Motions are built from the
    /// fixture's own anatomy (EFT hinge axes, measured bind flexion, bone directions), independently of the table's frames.
    /// Every motion but the hanging limb's axial rotation must land within 3° of the table's anatomical range.
    /// </summary>
    private static void AnatomyReach(StringBuilder json, StringBuilder summary)
    {
        summary.Append("## Anatomical reach\n\nEach motion swept from anatomical zero with the parent at bind until the anatomical descriptor's ")
            .Append("limit is violated by more than 0.5° (hip and shoulder flexion and abduction: swing cone only, since the axial rotation a ")
            .Append("limb arrives with depends on its path). Axial rotation of the hanging limb is measured from the hanging pose reached ")
            .Append("from bind by the shortest arc.\n\n")
            .Append("| joint | motion | table | reach |\n|---|---|---|---|\n");
        json.Append("\"anatomyReach\":[");
        new RigPose().Solve(RagdollRig.BindPosition[0], out Vector3[] positions, out Quaternion[] rotations);
        bool first = true;
        using (RagdollRig rig = new RagdollRig(positions, rotations))
        {
            for (int joint = 0; joint < RagdollRig.JointCount; joint++)
            {
                NativeApi.D6JointDesc desc = RagdollRigSimulation.Capture(rig, joint, JointLimitSource.Anatomy, 0, 0).D6;
                Quaternion parentBind = RagdollRig.BindRotation[RagdollRig.JointParent[joint]];
                Check(RigMeasure.LimitViolation(desc, parentBind * desc.ToneTarget.ToUnity(), parentBind) < 0.5f,
                    "the neutral posture lies inside the limits: " + Short(RagdollRigData.Joints[joint].Child));
                foreach (Motion motion in Motions(joint))
                {
                    Reach(joint, desc, motion, out float low, out float high);
                    bool met = Mathf.Abs(low - motion.SpecMin) <= 3f && Mathf.Abs(high - motion.SpecMax) <= 3f;
                    if (motion.Exact) Check(met, $"anatomical reach of {Short(RagdollRigData.Joints[joint].Child)} {motion.Name} is within 3° of the table");
                    json.Append(first ? "" : ",").Append("{\"joint\":\"").Append(RagdollRigData.Joints[joint].Child).Append("\",\"motion\":\"").Append(motion.Name)
                        .Append("\",\"tableMin\":").Append(F(motion.SpecMin)).Append(",\"tableMax\":").Append(F(motion.SpecMax))
                        .Append(",\"reachMin\":").Append(F(low)).Append(",\"reachMax\":").Append(F(high)).Append('}');
                    first = false;
                    summary.Append("| ").Append(Short(RagdollRigData.Joints[joint].Child)).Append(" | ").Append(motion.Name)
                        .Append(" | ").Append(F0(motion.SpecMin)).Append(" to ").Append(F0(motion.SpecMax))
                        .Append(" | ").Append(F0(low)).Append(" to ").Append(F0(high)).Append(" |\n");
                }
            }
        }
        json.Append(']');
        summary.Append('\n');
    }

    /// <summary>Walks a motion both ways from zero in 0.5° steps and returns the measured extremes still inside the limits.</summary>
    private static void Reach(int joint, in NativeApi.D6JointDesc desc, Motion motion, out float low, out float high)
    {
        int child = RagdollRig.JointChild[joint], parent = RagdollRig.JointParent[joint];
        Quaternion[] rotations = (Quaternion[])RagdollRig.BindRotation.Clone();
        low = high = float.NaN;
        for (int direction = -1; direction <= 1; direction += 2)
        {
            float reached = float.NaN;
            for (float angle = 0f; angle <= 200f; angle += 0.5f)
            {
                rotations[child] = motion.Rotation(direction * angle) * RagdollRig.BindRotation[child];
                if (RigMeasure.LimitViolation(desc, rotations[child], rotations[parent], !motion.SwingOnly) > 0.5f) break;
                reached = direction * angle;
            }
            if (direction < 0) low = reached;
            else high = reached;
        }
        if (low > high) (low, high) = (high, low);
    }

    private static IEnumerable<Motion> Motions(int joint)
    {
        int child = RagdollRig.JointChild[joint];
        string name = Short(RagdollRigData.Joints[joint].Child);
        Quaternion bind = RagdollRig.BindRotation[child];
        switch (RagdollRig.Roles[joint])
        {
        case JointRole.Hinge:
        {
            Vector3 hinge = RagdollRig.BindHinge[joint];
            float sign = RagdollRig.FlexionSign[joint];
            Quaternion[] rotations = (Quaternion[])RagdollRig.BindRotation.Clone();
            float bindFlexion = RigMeasure.Angles(joint, rotations).Flexion;
            bool knee = name.Contains("Calf");
            yield return new Motion
            {
                Name = "flexion", Exact = true, SpecMin = knee ? -2f : 0f, SpecMax = knee ? 140f : 145f,
                Rotation = angle => Quaternion.AngleAxis(sign * (angle - bindFlexion), hinge)
            };
            break;
        }
        case JointRole.Ball:
        {
            bool shoulder = name.Contains("Upperarm");
            float side = RagdollRig.Side[joint];
            Vector3 bone = RagdollRig.BoneDirection(bind);
            Quaternion hanging = Quaternion.FromToRotation(bone, Vector3.down);
            Vector3 abductionAxis = side > 0f ? Vector3.forward : Vector3.back;
            // Swing reach ignores twist: the axial rotation a limb arrives with depends on the path it took (Codman's paradox).
            yield return new Motion
            {
                Name = "flexion", SwingOnly = true, Exact = true, SpecMin = shoulder ? -45f : -20f, SpecMax = shoulder ? 160f : 115f,
                Rotation = angle => Quaternion.FromToRotation(bone, Quaternion.AngleAxis(angle, Vector3.left) * Vector3.down)
            };
            yield return new Motion
            {
                Name = "abduction", SwingOnly = true, Exact = true, SpecMin = shoulder ? -30f : -25f, SpecMax = shoulder ? 150f : 45f,
                Rotation = angle => Quaternion.FromToRotation(bone, Quaternion.AngleAxis(angle, abductionAxis) * Vector3.down)
            };
            // Axial rotation of the hanging limb, read relative to the hanging pose; positive turns the right limb's front inward.
            float internalRotation = shoulder ? 70f : 40f, externalRotation = shoulder ? 80f : 45f;
            yield return new Motion
            {
                Name = "axial (hanging)", SpecMin = side > 0f ? -externalRotation : -internalRotation, SpecMax = side > 0f ? internalRotation : externalRotation,
                Rotation = angle => Quaternion.AngleAxis(angle, Vector3.down) * hanging
            };
            break;
        }
        default:
        {
            bool head = name == "Head";
            bool lumbar = name == "Spine2";
            float extension = head ? -55f : -20f, flexion = head ? 50f : lumbar ? 45f : 40f;
            float axial = head ? 70f : lumbar ? 12f : 30f, lateral = head ? 40f : 20f;
            yield return new Motion
            {
                Name = "flexion", Exact = true, SpecMin = extension, SpecMax = flexion,
                Rotation = angle => Quaternion.AngleAxis(angle, Vector3.right)
            };
            yield return new Motion
            {
                Name = "lateral bend", Exact = true, SpecMin = -lateral, SpecMax = lateral,
                Rotation = angle => Quaternion.AngleAxis(angle, Vector3.forward)
            };
            yield return new Motion
            {
                Name = "axial", Exact = true, SpecMin = -axial, SpecMax = axial,
                Rotation = angle => Quaternion.AngleAxis(angle, Vector3.up)
            };
            break;
        }
        }
    }

    #endregion

    #region Scenario runs

    private sealed class JointStats
    {
        internal float FlexionMin = float.MaxValue, FlexionMax = float.MinValue, SecondaryMin = float.MaxValue, SecondaryMax = float.MinValue, AxialMax;
        internal JointAngles Final;
        internal float Violation, Separation, FinalSeparation, EntrySpeed;
        internal int Slams;
        internal bool Violating;
    }

    private sealed class RunResult
    {
        internal string Scenario, Config;
        internal readonly JointStats[] Joints = new JointStats[RagdollRig.JointCount];
        /// <summary>First time PhysX reports every body asleep; EFT's CorpseRagdoll waits for the same before it stops the corpse.</summary>
        internal float SleepSeconds = float.NaN;
        internal int Bounces;
        internal bool Finite = true;
        internal float RestAngularSpeed;
        /// <summary>Mean relative angular speed across the joints over the first 1.5 s (rad/s): how loosely the body folds.</summary>
        internal float FoldSpeed;
        /// <summary>Mean angle, in degrees, between each joint's final pose and its neutral posture.</summary>
        internal float NeutralDeviation;
        /// <summary>Mean wall time of one scene step over the first 1.5 s (ms), including the state readback.</summary>
        internal float StepMilliseconds;
        /// <summary>Reversals of the head's swing relative to the upper trunk above 1.5 rad/s: visible head oscillation.</summary>
        internal int NeckSwings;
        /// <summary>Head swing reversals above 0.5 rad/s relative to the upper trunk while the pelvis is slower than 0.15 m/s and the body is awake: wobble at rest.</summary>
        internal int HeadWobble;
        /// <summary>Pelvis body height above the scenario's ground level at the start and end of the run (m).</summary>
        internal float PelvisStart, PelvisEnd;
        /// <summary>Pelvis height at 5 s (m), when Rupture's default Ragdoll Sleep Time freezes a corpse that is still moving.</summary>
        internal float PelvisAtCap;
        /// <summary>Body heights above the ground at the end of the run (m), in rig body order.</summary>
        internal readonly float[] FinalHeights = new float[RagdollRig.BodyCount];
        /// <summary>Left knee and hip flexion at the start (°), to verify the scenario pose.</summary>
        internal float KneeStart, HipStart;
        /// <summary>Distance between the two knee joints at the start and its minimum over the run (m).</summary>
        internal float KneeGapStart, KneeGapMin = float.MaxValue;
        /// <summary>Seconds until the pelvis has dropped halfway from its start height to lying height; NaN if it never does.</summary>
        internal float CollapseSeconds = float.NaN;

        internal int TotalSlams
        {
            get
            {
                int total = 0;
                foreach (JointStats joint in Joints) total += joint.Slams;
                return total;
            }
        }

        internal void WriteJson(StringBuilder json)
        {
            json.Append("{\"scenario\":\"").Append(Scenario).Append("\",\"config\":\"").Append(Config).Append("\",\"finite\":").Append(Finite ? "true" : "false")
                .Append(",\"sleepSeconds\":").Append(F(SleepSeconds))
                .Append(",\"restAngularSpeed\":").Append(F(RestAngularSpeed)).Append(",\"foldSpeed\":").Append(F(FoldSpeed))
                .Append(",\"neutralDeviation\":").Append(F(NeutralDeviation)).Append(",\"pelvisBounces\":").Append(Bounces)
                .Append(",\"neckSwings\":").Append(NeckSwings).Append(",\"pelvisStart\":").Append(F(PelvisStart)).Append(",\"pelvisEnd\":").Append(F(PelvisEnd))
                .Append(",\"kneeStart\":").Append(F(KneeStart)).Append(",\"hipStart\":").Append(F(HipStart))
                .Append(",\"slams\":").Append(TotalSlams).Append(",\"joints\":[");
            for (int index = 0; index < Joints.Length; index++)
            {
                JointStats joint = Joints[index];
                json.Append(index == 0 ? "" : ",").Append("{\"joint\":\"").Append(RagdollRigData.Joints[index].Child).Append("\",\"role\":\"")
                    .Append(RagdollRig.Roles[index]).Append("\",\"flexionMin\":").Append(F(joint.FlexionMin)).Append(",\"flexionMax\":").Append(F(joint.FlexionMax))
                    .Append(",\"secondaryMin\":").Append(F(joint.SecondaryMin)).Append(",\"secondaryMax\":").Append(F(joint.SecondaryMax))
                    .Append(",\"axialMaxAbs\":").Append(F(joint.AxialMax)).Append(",\"finalFlexion\":").Append(F(joint.Final.Flexion))
                    .Append(",\"finalSecondary\":").Append(F(joint.Final.Secondary)).Append(",\"finalAxial\":").Append(F(joint.Final.Axial))
                    .Append(",\"limitViolationMax\":").Append(F(joint.Violation)).Append(",\"separationMaxCm\":").Append(F(joint.Separation * 100f))
                    .Append(",\"finalSeparationCm\":").Append(F(joint.FinalSeparation * 100f))
                    .Append(",\"slams\":").Append(joint.Slams).Append(",\"slamSpeedMax\":").Append(F(joint.EntrySpeed)).Append('}');
            }
            json.Append("],\"targets\":[");
            bool first = true;
            foreach (Target target in Targets)
            {
                float value = target.Measure(this);
                json.Append(first ? "" : ",").Append("{\"name\":\"").Append(Escape(target.Name)).Append("\",\"value\":").Append(F(value))
                    .Append(",\"limit\":\"").Append(Escape(target.Limit)).Append("\",\"met\":").Append(target.Met(value) ? "true" : "false").Append('}');
                first = false;
            }
            json.Append("]}");
        }

        internal void WriteSummary(StringBuilder summary)
        {
            int met = 0;
            foreach (Target target in Targets)
                if (target.Met(target.Measure(this))) met++;
            summary.Append("| ").Append(Config).Append(" | ").Append(F1(SleepSeconds)).Append(" | ").Append(Bounces).Append(" | ").Append(TotalSlams)
                .Append(" | ").Append(F0(Worst(j => j.Violation, out string violationJoint))).Append(' ').Append(violationJoint)
                .Append(" | ").Append(F1(Worst(j => j.Separation * 100f, out string separationJoint))).Append(' ').Append(separationJoint)
                .Append(" | ").Append(F0(Mathf.Min(Joints[Joint("LForearm1")].FlexionMin, Joints[Joint("RForearm1")].FlexionMin)))
                .Append(" | ").Append(F0(Mathf.Min(Joints[Joint("LCalf")].FlexionMin, Joints[Joint("RCalf")].FlexionMin)))
                .Append(" | ").Append(F0(Mathf.Max(Joints[Joint("LThigh1")].AxialMax, Joints[Joint("RThigh1")].AxialMax)))
                .Append(" | ").Append(F0(Joints[Joint("Head")].AxialMax))
                .Append(" | ").Append(NeckSwings)
                .Append(" | ").Append(F0(PelvisStart * 100f)).Append(" → ").Append(F0(PelvisAtCap * 100f)).Append(" → ").Append(F0(PelvisEnd * 100f))
                .Append(" | ").Append(F0(Mathf.Max(Joints[Joint("LCalf")].Final.Flexion, Joints[Joint("RCalf")].Final.Flexion)))
                .Append(" | ").Append(F0(Mathf.Max(Joints[Joint("LThigh1")].Final.Flexion, Joints[Joint("RThigh1")].Final.Flexion)))
                .Append(" | ").Append(F0(KneeStart)).Append(" / ").Append(F0(HipStart))
                .Append(" | ").Append(F1(CollapseSeconds))
                .Append(" | ").Append(F0(KneeGapStart * 100f)).Append(" → ").Append(F0(KneeGapMin * 100f))
                .Append(" | ").Append(met).Append('/').Append(Targets.Length).Append(" |\n");
        }

        private float Worst(Func<JointStats, float> metric, out string joint)
        {
            float worst = float.MinValue;
            joint = "";
            for (int index = 0; index < Joints.Length; index++)
            {
                float value = metric(Joints[index]);
                if (value <= worst) continue;
                worst = value;
                joint = Short(RagdollRigData.Joints[index].Child);
            }
            return worst;
        }
    }

    /// <summary>Runs every configuration over <see cref="SweepScenarios"/> and reports how many corpses end propped up.</summary>
    private static void StanceSweep(NativeApi api, StringBuilder summary, StringBuilder json)
    {
        Scenario[] scenarios = SweepScenarios();
        summary.Append("\n## Standing deaths sweep\n\n").Append(SweepCount)
            .Append(" seeded standing deaths (stance, drift up to 1 m/s, 3-10 N·s to the head or chest). Propped: pelvis body above 25 cm ")
            .Append("(lying is 9-15 cm) at 5 s, when the default Ragdoll Sleep Time freezes the corpse, and at 8 s. Asleep: PhysX put every ")
            .Append("body to sleep within 5 s, which makes Rupture freeze the corpse where it is. Knees knock: the two knee joints come ")
            .Append("closer than 18 cm (the calves touch at 17 cm). Half-collapse: mean seconds until the pelvis has dropped halfway to ")
            .Append("lying height. Variety: mean standard deviation of the final joint angles across the deaths (°).\n\n")
            .Append("| config | propped at 5 s | propped at 8 s | propped and asleep by 5 s | mean pelvis at 5 s cm | neck swings | head wobble | fold speed | asleep by 5 s | knees knock | mean min knee gap cm | half-collapse s | variety ° |\n")
            .Append("|---|---|---|---|---|---|---|---|---|---|---|---|---|\n");
        json.Append(",\"sweep\":[");
        bool first = true;
        foreach (RigConfig config in Configs)
        {
            int proppedCap = 0, proppedEnd = 0, proppedAsleep = 0, swings = 0, wobble = 0, asleep = 0, knock = 0, collapsed = 0;
            float pelvis = 0f, fold = 0f, kneeGap = 0f, collapse = 0f;
            float[] angleSum = new float[RagdollRig.JointCount * 2], angleSquares = new float[RagdollRig.JointCount * 2];
            foreach (Scenario scenario in scenarios)
            {
                RunResult result = Run(api, scenario, config);
                if (result.KneeGapMin < 0.18f) knock++;
                kneeGap += result.KneeGapMin;
                if (!float.IsNaN(result.CollapseSeconds))
                {
                    collapse += result.CollapseSeconds;
                    collapsed++;
                }
                for (int joint = 0; joint < RagdollRig.JointCount; joint++)
                {
                    JointAngles final = result.Joints[joint].Final;
                    angleSum[joint * 2] += final.Flexion;
                    angleSquares[joint * 2] += final.Flexion * final.Flexion;
                    angleSum[joint * 2 + 1] += final.Secondary;
                    angleSquares[joint * 2 + 1] += final.Secondary * final.Secondary;
                }
                bool sleptByCap = !float.IsNaN(result.SleepSeconds) && result.SleepSeconds <= 5f;
                if (result.PelvisAtCap > 0.25f) proppedCap++;
                if (result.PelvisEnd > 0.25f) proppedEnd++;
                if (result.PelvisAtCap > 0.25f && sleptByCap) proppedAsleep++;
                if (sleptByCap) asleep++;
                swings += result.NeckSwings;
                wobble += result.HeadWobble;
                fold += result.FoldSpeed;
                pelvis += result.PelvisAtCap;
                json.Append(first ? "" : ",").Append("{\"scenario\":\"").Append(scenario.Name).Append("\",\"config\":\"").Append(config.Name)
                    .Append("\",\"pelvisAtCap\":").Append(F(result.PelvisAtCap)).Append(",\"pelvisEnd\":").Append(F(result.PelvisEnd))
                    .Append(",\"sleepSeconds\":").Append(F(result.SleepSeconds)).Append(",\"neckSwings\":").Append(result.NeckSwings)
                    .Append(",\"finalFlexion\":{");
                for (int joint = 0; joint < RagdollRig.JointCount; joint++)
                    json.Append(joint == 0 ? "" : ",").Append('"').Append(Short(RagdollRigData.Joints[joint].Child)).Append("\":").Append(F(result.Joints[joint].Final.Flexion));
                json.Append("},\"heights\":{");
                for (int body = 0; body < RagdollRig.BodyCount; body++)
                    json.Append(body == 0 ? "" : ",").Append('"').Append(Short(RagdollRigData.Bodies[body].Name)).Append("\":").Append(F(result.FinalHeights[body]));
                json.Append("}}");
                first = false;
            }
            summary.Append("| ").Append(config.Name).Append(" | ").Append(proppedCap).Append('/').Append(SweepCount).Append(" | ").Append(proppedEnd)
                .Append('/').Append(SweepCount).Append(" | ").Append(proppedAsleep).Append(" | ").Append(F0(pelvis / SweepCount * 100f))
                .Append(" | ").Append(swings).Append(" | ").Append(wobble).Append(" | ").Append((fold / SweepCount).ToString("0.00", CultureInfo.InvariantCulture))
                .Append(" | ").Append(asleep).Append('/').Append(SweepCount)
                .Append(" | ").Append(knock).Append('/').Append(SweepCount).Append(" | ").Append(F0(kneeGap / SweepCount * 100f))
                .Append(" | ").Append(collapsed > 0 ? (collapse / collapsed).ToString("0.00", CultureInfo.InvariantCulture) : "-")
                .Append(" | ").Append(F0(Variety(angleSum, angleSquares))).Append(" |\n");
        }
        json.Append(']');
    }

    /// <summary>Mean standard deviation of the summed final angles over <see cref="SweepCount"/> runs.</summary>
    private static float Variety(float[] sums, float[] squares)
    {
        float total = 0f;
        for (int index = 0; index < sums.Length; index++)
        {
            float mean = sums[index] / SweepCount;
            total += Mathf.Sqrt(Mathf.Max(0f, squares[index] / SweepCount - mean * mean));
        }
        return total / sums.Length;
    }

    /// <summary>Per configuration across every scenario: slams, worst and mean-worst limit overshoot and anchor gap, targets met.</summary>
    private static void AppendTotals(StringBuilder summary, List<RunResult> results)
    {
        summary.Append("\n## All scenarios\n\nFold speed: mean relative joint angular speed over the first 1.5 s (rad/s). Neutral: mean final ")
            .Append("angle from the neutral posture (°). Asleep: runs with every body asleep within the run. Step: mean wall time ")
            .Append("of one step over the first 1.5 s (ms, one rig, single-threaded).\n\n")
            .Append("| config | slams | worst overshoot ° | mean worst overshoot ° | worst anchor gap cm | mean worst anchor gap cm | fold speed | neutral ° | asleep | neck swings | targets met | step ms |\n")
            .Append("|---|---|---|---|---|---|---|---|---|---|---|---|\n");
        foreach (RigConfig config in Configs)
        {
            int slams = 0, met = 0, targets = 0, runs = 0, asleep = 0, neckSwings = 0;
            float worstOver = 0f, overSum = 0f, worstGap = 0f, gapSum = 0f, fold = 0f, neutral = 0f, stepMs = 0f;
            foreach (RunResult result in results)
            {
                if (result.Config != config.Name) continue;
                runs++;
                slams += result.TotalSlams;
                neckSwings += result.NeckSwings;
                fold += result.FoldSpeed;
                neutral += result.NeutralDeviation;
                stepMs += result.StepMilliseconds;
                if (!float.IsNaN(result.SleepSeconds)) asleep++;
                float over = 0f, gap = 0f;
                foreach (JointStats joint in result.Joints)
                {
                    over = Mathf.Max(over, joint.Violation);
                    gap = Mathf.Max(gap, joint.Separation * 100f);
                }
                worstOver = Mathf.Max(worstOver, over);
                overSum += over;
                worstGap = Mathf.Max(worstGap, gap);
                gapSum += gap;
                foreach (Target target in Targets)
                {
                    targets++;
                    if (target.Met(target.Measure(result))) met++;
                }
            }
            summary.Append("| ").Append(config.Name).Append(" | ").Append(slams).Append(" | ").Append(F1(worstOver)).Append(" | ").Append(F1(overSum / runs))
                .Append(" | ").Append(F1(worstGap)).Append(" | ").Append(F1(gapSum / runs)).Append(" | ").Append((fold / runs).ToString("0.00", CultureInfo.InvariantCulture))
                .Append(" | ").Append(F0(neutral / runs)).Append(" | ").Append(asleep).Append('/').Append(runs)
                .Append(" | ").Append(neckSwings)
                .Append(" | ").Append(met).Append('/').Append(targets)
                .Append(" | ").Append((stepMs / runs).ToString("0.000", CultureInfo.InvariantCulture)).Append(" |\n");
        }
    }

    private static void AppendRunHeader(StringBuilder summary) =>
        summary.Append("| config | asleep s | pelvis bounces | slams | worst limit overshoot ° | worst anchor gap cm | elbow min flex ° | knee min flex ° | hip axial max ° | head axial max ° | neck swings | pelvis cm (start → 5 s → 8 s) | knee end ° | hip end ° | start knee / hip ° | half-collapse s | knee gap cm (start → min) | targets met |\n")
            .Append("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|\n");

    private static RunResult Run(NativeApi api, Scenario scenario, RigConfig config)
    {
        RagdollRig.ApplyEftPhysicsSettings();
        GameObject ground = BuildGround(scenario.Ground, out List<Collider> environment);
        RigPose pose = scenario.Pose();
        pose.Solve(scenario.Pelvis + Vector3.up * 2f, out Vector3[] positions, out Quaternion[] rotations);
        RagdollRig rig = new RagdollRig(positions, rotations);
        RunResult result = new RunResult { Scenario = scenario.Name, Config = config.Name };
        for (int index = 0; index < result.Joints.Length; index++) result.Joints[index] = new JointStats();
        try
        {
            rig.Lift(scenario.GroundHeight, scenario.Clearance);
            if (config.PositionIterations > 0)
                foreach (Rigidbody body in rig.Bodies)
                {
                    body.solverIterations = config.PositionIterations;
                    body.solverVelocityIterations = config.VelocityIterations;
                }
            using (RagdollRigSimulation simulation = new RagdollRigSimulation(api, rig, environment, config.Limits, scenario.Velocity,
                adjust: config.Adjust, solver: config.Solver))
            {
                if (config.DyingStrength > 0f)
                {
                    // Production shortens the dying phase for a lethal head or neck hit.
                    bool head = scenario.ImpulseBody != null && scenario.ImpulseBody.Contains("Head");
                    simulation.Hold(config.DyingStrength, config.DyingSeconds * (head ? DyingPhase.HeadHitScale : 1f), DyingPhase.Seed(scenario.Name));
                }
                if (scenario.ImpulseBody != null)
                {
                    int body = RagdollRig.IndexOf(scenario.ImpulseBody);
                    Collider main = rig.Colliders[body].Find(collider => collider.gameObject == rig.Bodies[body].gameObject);
                    simulation.Impulse(body, scenario.Impulse, main.bounds.center);
                }
                int pelvisBody = RagdollRig.IndexOf("Base HumanPelvis");
                result.PelvisStart = simulation.Positions[pelvisBody].y - scenario.GroundHeight;
                result.KneeStart = RigMeasure.Angles(Joint("LCalf"), simulation.Rotations).Flexion;
                result.HipStart = RigMeasure.Angles(Joint("LThigh1"), simulation.Rotations).Flexion;
                Simulate(simulation, result, scenario.GroundHeight);
                result.PelvisEnd = simulation.Positions[pelvisBody].y - scenario.GroundHeight;
                result.PelvisAtCap -= scenario.GroundHeight;
                for (int body = 0; body < RagdollRig.BodyCount; body++) result.FinalHeights[body] = simulation.Positions[body].y - scenario.GroundHeight;
            }
        }
        finally
        {
            rig.Dispose();
            UnityEngine.Object.DestroyImmediate(ground);
        }
        Check(result.Finite, $"{scenario.Name}/{config.Name}: poses stay finite");
        float worstGap = 0f;
        foreach (JointStats joint in result.Joints) worstGap = Mathf.Max(worstGap, joint.Separation);
        Check(worstGap < 0.25f, $"{scenario.Name}/{config.Name}: no joint pulls apart by 25 cm or more");
        return result;
    }

    private static void Simulate(RagdollRigSimulation simulation, RunResult result, float groundHeight)
    {
        int leftKnee = RagdollRig.IndexOf("Base HumanLCalf"), rightKnee = RagdollRig.IndexOf("Base HumanRCalf");
        result.KneeGapStart = Vector3.Distance(simulation.Positions[leftKnee], simulation.Positions[rightKnee]);
        // Lying, the pelvis body sits 9-15 cm above the ground.
        float halfway = groundHeight + 0.12f + 0.5f * (result.PelvisStart - 0.12f);
        int steps = Mathf.RoundToInt(RunSeconds / RagdollRigSimulation.StepSeconds);
        int restWindow = Mathf.RoundToInt(1f / RagdollRigSimulation.StepSeconds);
        bool falling = false;
        float restSpeed = 0f, foldSpeed = 0f;
        int restSamples = 0, foldSamples = 0;
        int foldWindow = Mathf.RoundToInt(1.5f / RagdollRigSimulation.StepSeconds);
        int pelvis = RagdollRig.IndexOf("Base HumanPelvis");
        int head = RagdollRig.IndexOf("Base HumanHead"), neckParent = RagdollRig.JointParent[Joint("Head")];
        Vector3 lastNeckSwing = Vector3.zero, lastWobble = Vector3.zero;
        System.Diagnostics.Stopwatch stepTimer = new System.Diagnostics.Stopwatch();
        for (int step = 1; step <= steps; step++)
        {
            stepTimer.Start();
            simulation.Step();
            stepTimer.Stop();
            // Time only the first 1.5 s, while the body is awake in every configuration.
            if (step == foldWindow) result.StepMilliseconds = (float)stepTimer.Elapsed.TotalMilliseconds / foldWindow;
            float time = step * RagdollRigSimulation.StepSeconds;
            for (int body = 0; body < RagdollRig.BodyCount; body++)
            {
                if (!IsFinite(simulation.Positions[body]) || !IsFinite(simulation.Rotations[body]))
                {
                    result.Finite = false;
                    return;
                }
                if (step > steps - restWindow)
                {
                    restSpeed += simulation.AngularVelocities[body].magnitude;
                    restSamples++;
                }
            }
            if (simulation.AllSleeping && float.IsNaN(result.SleepSeconds)) result.SleepSeconds = time;
            result.KneeGapMin = Mathf.Min(result.KneeGapMin, Vector3.Distance(simulation.Positions[leftKnee], simulation.Positions[rightKnee]));
            if (float.IsNaN(result.CollapseSeconds) && result.PelvisStart > 0.3f && simulation.Positions[pelvis].y < halfway) result.CollapseSeconds = time;
            if (step == Mathf.RoundToInt(5f / RagdollRigSimulation.StepSeconds)) result.PelvisAtCap = simulation.Positions[pelvis].y;
            // A neck swing: the head's angular velocity relative to the upper trunk reverses while faster than 1.5 rad/s.
            Vector3 neck = simulation.AngularVelocities[head] - simulation.AngularVelocities[neckParent];
            if (neck.sqrMagnitude > 1.5f * 1.5f)
            {
                if (Vector3.Dot(neck, lastNeckSwing) < 0f) result.NeckSwings++;
                lastNeckSwing = neck;
            }
            if (!simulation.AllSleeping && simulation.Velocities[pelvis].sqrMagnitude < 0.15f * 0.15f && neck.sqrMagnitude > 0.5f * 0.5f)
            {
                if (Vector3.Dot(neck, lastWobble) < 0f) result.HeadWobble++;
                lastWobble = neck;
            }
            float vertical = simulation.Velocities[pelvis].y;
            if (vertical < -0.5f) falling = true;
            else if (falling && vertical > 0.3f)
            {
                result.Bounces++;
                falling = false;
            }
            for (int joint = 0; joint < RagdollRig.JointCount; joint++)
            {
                Sample(simulation, joint, result.Joints[joint], step == steps);
                if (step > foldWindow) continue;
                foldSpeed += (simulation.AngularVelocities[RagdollRig.JointChild[joint]] - simulation.AngularVelocities[RagdollRig.JointParent[joint]]).magnitude;
                foldSamples++;
            }
        }
        result.RestAngularSpeed = restSamples > 0 ? restSpeed / restSamples : 0f;
        result.FoldSpeed = foldSamples > 0 ? foldSpeed / foldSamples : 0f;
        float deviation = 0f;
        for (int joint = 0; joint < RagdollRig.JointCount; joint++)
        {
            HumanJointAnatomy.TryGet(RagdollRigData.Joints[joint].Child, RagdollRigData.Joints[joint].Parent, out AnatomicalJointLimits anatomy);
            int child = RagdollRig.JointChild[joint], parent = RagdollRig.JointParent[joint];
            deviation += Quaternion.Angle(anatomy.Neutral, Quaternion.Inverse(simulation.Rotations[parent]) * simulation.Rotations[child]);
        }
        result.NeutralDeviation = deviation / RagdollRig.JointCount;
    }

    private static void Sample(RagdollRigSimulation simulation, int joint, JointStats stats, bool last)
    {
        int child = RagdollRig.JointChild[joint], parent = RagdollRig.JointParent[joint];
        JointAngles angles = RigMeasure.Angles(joint, simulation.Rotations);
        stats.FlexionMin = Mathf.Min(stats.FlexionMin, angles.Flexion);
        stats.FlexionMax = Mathf.Max(stats.FlexionMax, angles.Flexion);
        stats.SecondaryMin = Mathf.Min(stats.SecondaryMin, angles.Secondary);
        stats.SecondaryMax = Mathf.Max(stats.SecondaryMax, angles.Secondary);
        stats.AxialMax = Mathf.Max(stats.AxialMax, Mathf.Abs(angles.Axial));
        if (last) stats.Final = angles;
        NativeApi.D6JointDesc desc = simulation.JointDescs[joint];
        float violation = RigMeasure.LimitViolation(desc, simulation.Rotations[child], simulation.Rotations[parent]);
        stats.Violation = Mathf.Max(stats.Violation, violation);
        float separation = RigMeasure.Separation(desc, simulation.Positions[child], simulation.Rotations[child], simulation.Positions[parent], simulation.Rotations[parent]);
        stats.Separation = Mathf.Max(stats.Separation, separation);
        if (last) stats.FinalSeparation = separation;
        bool violating = violation > 0.5f;
        if (violating && !stats.Violating)
        {
            // A limit reached at speed: hard stops turn this into the visible snap and rebound.
            float speed = (simulation.AngularVelocities[child] - simulation.AngularVelocities[parent]).magnitude;
            stats.EntrySpeed = Mathf.Max(stats.EntrySpeed, speed);
            if (speed > 3f) stats.Slams++;
        }
        stats.Violating = violating;
    }

    private static GameObject BuildGround(Ground ground, out List<Collider> colliders)
    {
        GameObject root = new GameObject("fixture ground") { layer = RagdollRig.EnvironmentLayer };
        colliders = new List<Collider>();
        AddBox(root, colliders, new Vector3(0f, -0.5f, 0f), new Vector3(40f, 1f, 40f));
        if (ground == Ground.Ledge) AddBox(root, colliders, new Vector3(0f, 0.5f, -2f), new Vector3(4f, 1f, 4f));
        if (ground == Ground.Stairs)
        {
            // A landing 1.6 m above the ground, then eight 0.2 m risers with 0.28 m treads descending along +Z (the last onto the ground).
            const float rise = 0.2f, run = 0.28f;
            AddBox(root, colliders, new Vector3(0f, 0.8f, -1.5f), new Vector3(3f, 1.6f, 3f));
            for (int step = 1; step <= 7; step++)
            {
                float top = 1.6f - rise * step;
                AddBox(root, colliders, new Vector3(0f, top * 0.5f, run * (step - 0.5f)), new Vector3(3f, top, run));
            }
        }
        return root;
    }

    private static void AddBox(GameObject root, List<Collider> colliders, Vector3 center, Vector3 size)
    {
        BoxCollider box = root.AddComponent<BoxCollider>();
        box.center = center;
        box.size = size;
        colliders.Add(box);
    }

    #endregion

    #region Targets

    /// <summary>An anatomical expectation for a run; baseline configurations are expected to miss some of them.</summary>
    private sealed class Target
    {
        internal string Name, Limit;
        internal Func<RunResult, float> Measure;
        internal Func<float, bool> Met;
    }

    private static int Joint(string shortName) => RagdollRig.JointOf("Base Human" + shortName);

    /// <summary>
    /// Approximate passive ranges of motion for an adult (clinical norms) plus solver quality; values are degrees unless named.
    /// Hinge flexion is anatomical (0 = straight, negative = hyperextension).
    /// </summary>
    private static readonly Target[] Targets =
    {
        new Target { Name = "elbow hyperextension", Limit = ">= -5", Met = v => v >= -5f,
            Measure = r => Mathf.Min(r.Joints[Joint("LForearm1")].FlexionMin, r.Joints[Joint("RForearm1")].FlexionMin) },
        new Target { Name = "elbow flexion", Limit = "<= 150", Met = v => v <= 150f,
            Measure = r => Mathf.Max(r.Joints[Joint("LForearm1")].FlexionMax, r.Joints[Joint("RForearm1")].FlexionMax) },
        new Target { Name = "knee hyperextension", Limit = ">= -5", Met = v => v >= -5f,
            Measure = r => Mathf.Min(r.Joints[Joint("LCalf")].FlexionMin, r.Joints[Joint("RCalf")].FlexionMin) },
        new Target { Name = "knee flexion", Limit = "<= 150", Met = v => v <= 150f,
            Measure = r => Mathf.Max(r.Joints[Joint("LCalf")].FlexionMax, r.Joints[Joint("RCalf")].FlexionMax) },
        new Target { Name = "hip axial rotation from bind", Limit = "<= 45", Met = v => v <= 45f,
            Measure = r => Mathf.Max(r.Joints[Joint("LThigh1")].AxialMax, r.Joints[Joint("RThigh1")].AxialMax) },
        new Target { Name = "hip extension (thigh behind vertical)", Limit = ">= -30", Met = v => v >= -30f,
            Measure = r => Mathf.Min(r.Joints[Joint("LThigh1")].FlexionMin, r.Joints[Joint("RThigh1")].FlexionMin) },
        new Target { Name = "head axial rotation", Limit = "<= 80", Met = v => v <= 80f, Measure = r => r.Joints[Joint("Head")].AxialMax },
        new Target { Name = "head lateral tilt", Limit = "<= 45", Met = v => v <= 45f,
            Measure = r => Mathf.Max(-r.Joints[Joint("Head")].SecondaryMin, r.Joints[Joint("Head")].SecondaryMax) },
        new Target { Name = "worst anchor gap cm", Limit = "<= 2", Met = v => v <= 2f, Measure = r =>
        {
            float worst = 0f;
            foreach (JointStats joint in r.Joints) worst = Mathf.Max(worst, joint.Separation * 100f);
            return worst;
        } },
        new Target { Name = "asleep seconds", Limit = "<= 4", Met = v => !float.IsNaN(v) && v <= 4f, Measure = r => r.SleepSeconds },
        new Target { Name = "pelvis bounces", Limit = "<= 1", Met = v => v <= 1f, Measure = r => r.Bounces }
    };

    #endregion

    #region Formatting

    private static bool IsFinite(Vector3 value) => !float.IsNaN(value.x + value.y + value.z) && !float.IsInfinity(value.x + value.y + value.z);
    private static bool IsFinite(Quaternion value) => !float.IsNaN(value.x + value.y + value.z + value.w);
    private static string F(float value) => float.IsNaN(value) || float.IsInfinity(value) ? "null" : value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string F0(float value) => float.IsNaN(value) ? "-" : value.ToString("0", CultureInfo.InvariantCulture);
    private static string F1(float value) => float.IsNaN(value) ? "never" : value.ToString("0.0", CultureInfo.InvariantCulture);
    private static string Short(string bodyName) => bodyName.Replace("Base Human", "");
    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");

    #endregion
}
#endif
