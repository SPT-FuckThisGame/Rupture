using System;
using System.Reflection;
using EFT.Interactive;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;

namespace Rupture.Ragdolls.Patches;

internal static class RootVelocityHooks
{
    private static HookSet _hooks;

    internal static bool Available => _hooks != null;

    internal static void Install() => _hooks = HookSet.TryStart("Root velocity capture", "corpses keep the stock starting movement.",
        () => new ModulePatch[] { new StartPatch() });

    internal static void Shutdown()
    {
        _hooks?.Stop();
        _hooks = null;
    }

    private sealed class StartPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("RootVelocityStartPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(CorpseRagdoll), "Start");

        [PatchPrefix]
        [HarmonyPriority(Priority.First)]
        private static void Prefix(CorpseRagdoll __instance, out RootVelocityExperiment.Record __state)
        {
            Probe.Hit();
            __state = null;
            try { __state = RootVelocityExperiment.BeforeStart(__instance, __instance._velocity); }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchPostfix]
        private static void Postfix(CorpseRagdoll __instance, RootVelocityExperiment.Record __state, bool __runOriginal)
        {
            try
            {
                RootVelocityExperiment.AfterStart(__state, __instance._velocity, __runOriginal);
                AngularDriveExperiment.Capture(__state);
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }
}
