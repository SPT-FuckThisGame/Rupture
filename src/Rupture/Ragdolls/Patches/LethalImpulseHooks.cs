using System;
using System.Reflection;
using EFT;
using SPTushonka.Reflection.Patching;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;
using UnityEngine;

namespace Rupture.Ragdolls.Patches;

internal static class LethalImpulseHooks
{
    private static HookSet _hooks;

    /// <summary>The correction needs the stock impulse as well, which <see cref="RagdollHooks"/> hooks with the corpse lifecycle.</summary>
    internal static bool Available => _hooks != null && RagdollHooks.CorpseLifecycleHooked;

    internal static void Install() => _hooks = HookSet.TryStart("Lethal impulse correction", "existing impulses are unchanged.",
        () => new ModulePatch[] { new QueuePatch(), new SmoothStepPatch(), new PhysicsStepPatch() });

    internal static void Shutdown()
    {
        _hooks?.Stop();
        _hooks = null;
    }

    /// <summary>EFT's death impulse descriptor; the engine call that stores it on the ragdoll is inlined here.</summary>
    private sealed class QueuePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("LethalImpulseQueuePatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(Player), nameof(Player.ApplyCorpseImpulse));

        [PatchPrefix]
        private static void Prefix(Player __instance, out LethalImpulseExperiment.QueueState __state)
        {
            Probe.Hit();
            __state = default;
            try
            {
                var ragdoll = __instance.Corpse?.Ragdoll;
                if (ragdoll != null) __state = LethalImpulseExperiment.BeforeStockQueue(ragdoll);
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchPostfix]
        private static void Postfix(Player __instance, LethalImpulseExperiment.QueueState __state, bool __runOriginal)
        {
            if (!__state.Observed) return;
            try
            {
                var damage = __instance.LastDamageInfo;
                LethalImpulseExperiment.StockQueued(__instance.Corpse.Ragdoll, damage.HitCollider, damage.Direction, damage.HitPoint,
                    __instance._corpseAppliedForce, __state, __runOriginal);
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    /// <summary>
    /// Brackets one real step of the default scene for <see cref="LethalImpulseExperiment"/>. EFT's update gate and the
    /// frame count say nothing about it: the gate can be on without a simulation.
    /// </summary>
    private struct NativeStep
    {
        [ThreadStatic] private static int _depth;
        private bool _observed, _ran;

        internal static NativeStep Begin(bool simulates)
        {
            NativeStep step = default;
            if (!simulates || !LethalImpulseExperiment.Enabled) return step;
            step._observed = true;
            if (_depth++ == 0) LethalImpulseExperiment.BeforeNativeStep();
            return step;
        }

        internal void Ran(bool ranOriginal) => _ran = ranOriginal;

        internal void End(Exception exception)
        {
            if (_observed && --_depth == 0) LethalImpulseExperiment.AfterNativeStep(exception == null && _ran);
        }
    }

    /// <summary>Raids step the scene in EFT's smooth mode, where the native code holds its own copy of <c>Physics.Simulate</c>.</summary>
    private sealed class SmoothStepPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("LethalImpulseSmoothStepPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(PhysicsExtensions.Simulation), nameof(PhysicsExtensions.Simulation.Update));

        [PatchPrefix]
        private static void Prefix(out NativeStep __state)
        {
            Probe.Hit();
            __state = default;
            try
            {
                __state = NativeStep.Begin(PhysicsExtensions.Simulation.UpdateMode == PhysicsExtensions.Simulation.UpdateModeType.SmoothSimulate &&
                    PhysicsExtensions.Simulation.CanRunSimulate && Time.deltaTime > 0f);
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchPostfix]
        private static void Postfix(ref NativeStep __state, bool __runOriginal) => __state.Ran(__runOriginal);

        [PatchFinalizer]
        private static Exception Finalizer(Exception __exception, NativeStep __state)
        {
            try { __state.End(__exception); }
            catch (Exception exception) { Probe.Fail(exception); }
            return __exception;
        }
    }

    /// <summary>EFT's other step modes, and mods that simulate the scene themselves.</summary>
    private sealed class PhysicsStepPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("LethalImpulsePhysicsStepPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(Physics), nameof(Physics.Simulate), typeof(float));

        [PatchPrefix]
        private static void Prefix(float step, out NativeStep __state)
        {
            Probe.Hit();
            __state = default;
            try { __state = NativeStep.Begin(step > 0f && Physics.simulationMode == SimulationMode.Script); }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchPostfix]
        private static void Postfix(ref NativeStep __state, bool __runOriginal) => __state.Ran(__runOriginal);

        [PatchFinalizer]
        private static Exception Finalizer(Exception __exception, NativeStep __state)
        {
            try { __state.End(__exception); }
            catch (Exception exception) { Probe.Fail(exception); }
            return __exception;
        }
    }
}
