using System;
using System.Collections.Generic;
using EFT.Interactive;
using Rupture.Ragdolls.External;
using UnityEngine;

namespace Rupture.Ragdolls.Classes;

/// <summary>
/// The dying phase: right after death every corpse joint holds the pose it died in through native residual drives and
/// lets go on the <see cref="DyingPhase"/> schedule. Also hosts the RPT angular console comparison (baseline vs residual).
/// </summary>
internal static class AngularDriveExperiment
{
    internal sealed class Target { internal Rigidbody Child, Parent; internal Quaternion Relative; }
    internal sealed class Record
    {
        internal RootVelocityExperiment.Record Root;
        internal Target[] Targets;
        internal IExternalPhysicsJoint[] Joints = Array.Empty<IExternalPhysicsJoint>();
        internal bool Residual, Evaluated, Active, Prepared, InFlight, Closed, LifecycleEnded;
        internal float PeakError, PeakSpeed;
        internal string StopReason;
        internal bool CleanupWarning;
        internal float StartedAt;
        /// <summary><see cref="DyingPhase"/> strength and seconds for this death (seconds already shortened for a head hit).</summary>
        internal float Strength, Seconds;
        internal uint Seed;
        /// <summary>Seconds after <see cref="StartedAt"/> until the last hold has let go: <see cref="DyingPhase.MaxSeconds"/> until prepared.</summary>
        internal float Window = DyingPhase.MaxSeconds;
    }
    private static readonly List<Record> Records = new List<Record>(32);
    private static readonly string[] Events = new string[256];
    private static int _cursor, _count, _dropped;
    private static bool _residual;
    internal static bool Enabled { get; private set; }
    internal static void Baseline() => Select(false);
    internal static void Residual() => Select(true);
    private static void Select(bool residual)
    {
        if (!LethalImpulseExperiment.LocalComparisonAllowed || !ShadowRagdollWorld.AngularDrivesAvailable)
        { RupturePlugin.Log.InitializationWarning("RPT angular mode unchanged: requires a local raid / solo graphical host and the optional native angular capability."); return; }
        RootVelocityExperiment.Inherited();
        if (!RootVelocityExperiment.Enabled) return;
        Enabled = true; _residual = residual;
        RupturePlugin.Log.Initialization($"RPT angular experiment: mode={(residual ? "Residual" : "Baseline")}, velocity=Inherited fixed, lethal=RuptureOnly 1x fixed, window<={DyingPhase.MaxSeconds:F2}s. NEW deaths only; dump with RPTAngularDump; restore defaults with RPTAngularOff.");
    }
    internal static void Off()
    {
        Enabled = false; // live drives are cleared at the next safe owner boundary
        foreach (Record record in Records) if (!record.Active) record.Closed = true;
        RootVelocityExperiment.Off();
        RupturePlugin.Log.Initialization("RPT angular experiment off; active drive cancellation queued for the next scene-owner boundary. Defaults restored for new deaths.");
    }
    internal static bool Finite(Quaternion q) => RootVelocityExperiment.Finite(new Vector3(q.x, q.y, q.z)) &&
        !float.IsNaN(q.w) && !float.IsInfinity(q.w) && Mathf.Abs(q.x*q.x + q.y*q.y + q.z*q.z + q.w*q.w - 1f) < 0.01f;
    internal static void Capture(RootVelocityExperiment.Record root)
    {
        if (root == null || !root.Started || root.Evaluated ||
            (root.Production ? !root.Angular : !Enabled || !root.Inherited)) return;
        Expire(false);
        foreach (var existing in Records) if (ReferenceEquals(existing.Root.Ragdoll, root.Ragdoll)) return;
        if (!root.Production && Records.Count >= 32) { _dropped++; return; }
        var targets = new List<Target>(16);
        foreach (var spawner in root.Ragdoll._jointSpawners ?? Array.Empty<CharacterJointSpawner>())
        {
            var joint = spawner != null ? spawner.GetComponent<CharacterJoint>() : null;
            var child = joint != null ? joint.GetComponent<Rigidbody>() : null;
            var parent = joint != null ? joint.connectedBody : null;
            if (child == null || parent == null) continue;
            Quaternion relative = Quaternion.Inverse(parent.rotation) * child.rotation;
            if (!Finite(relative) || targets.Count >= 32) { Event(null, "excluded", "invalid pose or over-32 joints"); return; }
            targets.Add(new Target { Child = child, Parent = parent, Relative = relative });
        }
        float seconds = RuptureConfiguration.DyingHoldSeconds?.Value ?? DyingPhase.DefaultSeconds;
        if (HeadHit(root.Lethal?.Collider)) seconds *= DyingPhase.HeadHitScale;
        // Every peer derives the same schedule from the profile, so shared corpses buckle alike.
        string profile = root.Lethal?.Profile ?? (root.Ragdoll._owner as Corpse)?.PlayerProfileID;
        var record = new Record { Root = root, Targets = targets.ToArray(), Residual = root.Production || _residual, StartedAt = root.CreatedAt,
            Strength = RuptureConfiguration.DyingHoldStrength?.Value ?? DyingPhase.DefaultStrength, Seconds = seconds, Seed = DyingPhase.Seed(profile) };
        Records.Add(record);
        Event(record, "captured", $"connections={targets.Count}, strength={record.Strength:F2}, seconds={seconds:F2}, target=relative-body-pose-after-native-Start-before-first-simulation; no animation continuation");
    }
    /// <summary>True when the lethal hit landed on the head or neck: the brain stem stops at once, so the dying phase is shorter.</summary>
    private static bool HeadHit(Collider collider)
    {
        if (collider == null) return false;
        string name = collider.attachedRigidbody != null ? collider.attachedRigidbody.name : collider.name;
        return name.IndexOf("Head", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Neck", StringComparison.OrdinalIgnoreCase) >= 0;
    }
    internal static void BeforeExternalStep()
    {
        if (Records.Count == 0) return;
        Expire(true);
        foreach (var record in Records)
        {
            if (record.Closed) continue;
            if (record.Active)
            {
                if (record.StopReason != null) { Stop(record, record.StopReason); continue; }
                if ((!record.Root.Production && (!Enabled || record.Root.Lethal?.ComparisonInvalidated == true)) || !RootVelocityExperiment.Allowed(record.Root) ||
                    Time.realtimeSinceStartup - record.StartedAt >= record.Window ||
                    !ShadowRagdollWorld.TryObserveAngularDrives(record.Root.Ragdoll, record.Targets, out _, out _))
                    Stop(record, !record.Root.Production && !Enabled ? "experiment-off" : "window-ended-or-ownership-lost");
                continue;
            }
            if (record.Evaluated || !record.Root.Evaluated) continue;
            record.Evaluated = true;
            // Production resistance starts with simulation, so cold first-build
            // work cannot consume the entire window before any joint has stepped.
            if (record.Root.Production) record.StartedAt = Time.realtimeSinceStartup;
            float remaining = DyingPhase.MaxSeconds - (Time.realtimeSinceStartup - record.StartedAt);
            if ((!record.Root.Production && (!Enabled || !record.Root.Inherited)) || !record.Root.Prepared || remaining <= 0f)
            { Event(record, "excluded", "velocity/source comparison did not qualify before the angular window"); record.Closed = true; continue; }
            if (!ShadowRagdollWorld.TryPrepareAngularDrives(record.Root.Ragdoll, record.Targets, record.Residual, record.Strength,
                record.Seconds, record.Seed, remaining, out record.Joints, out float window, out float error, out string failure))
            { Event(record, "excluded", failure); record.Closed = true; continue; }
            record.Window = (Time.realtimeSinceStartup - record.StartedAt) + window;
            record.PeakError = error; record.Active = record.Prepared = true;
            Event(record, "prepared", $"joints={record.Joints.Length}, window={window:F4}s, initialMaxErrorDeg={error:F2}, residual={record.Residual}; half-cosine spring/damping/torque fade per joint, no waking or pose/velocity writes");
        }
    }
    internal static void ExternalStepSubmitted()
    {
        foreach (var record in Records)
            if (record.Prepared) { record.Prepared = false; record.InFlight = true; Event(record, "submitted", "first external step"); }
    }
    internal static void ExternalStepCompleted()
    {
        foreach (var record in Records)
        {
            if (!record.Active) continue;
            if (ShadowRagdollWorld.TryObserveAngularDrives(record.Root.Ragdoll, record.Targets, out float error, out float speed))
            { record.PeakError = Mathf.Max(record.PeakError, error); record.PeakSpeed = Mathf.Max(record.PeakSpeed, speed); }
            if (!record.InFlight) continue;
            record.InFlight = false;
            bool read = ShadowRagdollWorld.TryReadAngularDrives(record.Joints, out int live, out int active, out float torque, out float remaining, out string failure);
            // One batch can cover several steps, so short holds may already have let go here; only a drive without torque is a defect.
            bool valid = read && live == record.Joints.Length && (record.Residual ? active == 0 || torque > 0f : active == 0) &&
                (record.Root.Production || record.Root.Lethal?.ComparisonInvalidated != true) && RootVelocityExperiment.Allowed(record.Root);
            Event(record, "completed", $"valid={valid}, nativeRead={read}, joints={live}, activeDrives={active}, maxTorquePerRow={torque:F3}Nm, remaining={remaining:F4}s, peakErrorDeg={record.PeakError:F2}, peakAngularSpeed={record.PeakSpeed:F2}rad/s, reason={failure}");
            if (!valid) Stop(record, "first-readback-invalid");
        }
    }
    private static void Stop(Record record, string reason)
    {
        if (record.Closed) return;
        record.StopReason ??= reason;
        bool cleared = !record.Residual || ShadowRagdollWorld.TryClearAngularDrives(record.Joints, out _);
        bool read = ShadowRagdollWorld.TryReadAngularDrives(record.Joints, out int live, out int active, out _, out _, out string failure);
        record.Prepared = record.InFlight = false;
        if (!cleared || !read || active != 0)
        {
            if (!record.CleanupWarning)
            {
                record.CleanupWarning = true;
                Event(record, "cleanup-pending", $"reason={record.StopReason}, failure={failure}; retry at next owner boundary");
                RupturePlugin.Log.InitializationWarning("RPT angular cleanup pending; will retry at the next owner boundary. Inspect RPTAngularDump.");
            }
            return;
        }
        Event(record, "disabled", $"reason={record.StopReason}, clearAccepted={cleared}, nativeRead={read}, retainedJoints={live}, activeDrives={active}, peakErrorDeg={record.PeakError:F2}, peakAngularSpeed={record.PeakSpeed:F2}rad/s, failure={failure}");
        record.Active = false; record.Closed = true;
    }
    internal static void End(CorpseRagdoll ragdoll, string reason)
    {
        foreach (var record in Records)
            if (ReferenceEquals(record.Root.Ragdoll, ragdoll))
            {
                if (record.Active) Stop(record, reason); else record.Closed = true;
                if (!record.LifecycleEnded) { Event(record, "lifecycle-ended", reason); record.LifecycleEnded = true; }
            }
    }
    private static void Expire(bool boundary)
    {
        for (int i = Records.Count - 1; i >= 0; i--)
            if (Time.realtimeSinceStartup - Records[i].Root.CreatedAt >= 10f)
            {
                if (Records[i].Active && !boundary) continue;
                if (Records[i].Active) Stop(Records[i], "record-expired");
                if (!Records[i].Active) Records.RemoveAt(i);
            }
    }
    internal static void Reset()
    { Enabled = _residual = false; Records.Clear(); Array.Clear(Events, 0, Events.Length); _cursor = _count = _dropped = 0; }
    internal static void CorpseImpact(Corpse corpse, bool applied, float magnitude, string body)
    {
        if (!Enabled && RuptureConfiguration.AngularResistance?.Value != true && Records.Count == 0) return;
        Record match = null;
        foreach (var record in Records) if (ReferenceEquals(record.Root.Ragdoll, corpse?.Ragdoll)) { match = record; break; }
        Event(match, "corpse-hit", $"hitProfile={corpse?.PlayerProfileID}, applied={applied}, magnitude={magnitude:F4}Ns, body={body}; ordinary postmortem route, acceptance is not isolated integration evidence");
    }
    private static void Event(Record record, string stage, string detail)
    {
        string text = $"RPT angular lethalId={record?.Root.Lethal?.Id ?? 0}, profile={record?.Root.Lethal?.Profile ?? (record?.Root.Ragdoll?._owner as Corpse)?.PlayerProfileID}, mode={(record?.Residual == true ? "Residual" : "Baseline")}, frame={Time.frameCount}, t={Time.realtimeSinceStartup:F5}, ageMs={(record == null ? 0f : (Time.realtimeSinceStartup - record.Root.CreatedAt) * 1000f):F2}, stage={stage}: {detail}";
        Events[_cursor] = text.Length <= 1200 ? text : text.Substring(0, 1200); _cursor = (_cursor + 1) % 256; _count = Math.Min(_count + 1, 256);
    }
    internal static void Dump()
    {
        // Dump never mutates physics; pending cleanup belongs to the owner boundary.
        RupturePlugin.Log.Initialization($"RPT angular trace: configured={RuptureConfiguration.AngularResistance?.Value}, comparisonOverride={Enabled}, events={_count}/256, runtimeRecords={Records.Count}, droppedComparisonCaptures={_dropped}; compare prepared/completed valid=True and disabled activeDrives=0.");
        for (int i = 0; i < _count; i++) RupturePlugin.Log.Initialization(Events[(_cursor - _count + i + 256) % 256]);
        RootVelocityExperiment.Dump();
    }
}
