using System;
using System.Reflection;
using Comfort.Common;
using AbstractOperation = EFT.InventoryLogic.Operations.AbstractOperation;
using SPTushonka.Reflection.Patching;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;

namespace Rupture.Ragdolls.Patches;

internal sealed class HeadgearOperationPatch : RupturePatch
{
    private static readonly HookProbe Probe = new HookProbe(nameof(HeadgearOperationPatch));

    protected override MethodBase GetTargetMethod() =>
        Target(typeof(AbstractOperation), nameof(AbstractOperation.Execute), typeof(Callback));

    [PatchPrefix]
    private static void Prefix(AbstractOperation __instance, ref Callback callback)
    {
        Probe.Hit();
        try { HeadgearDiagnostics.ObserveOperation(__instance, ref callback); }
        catch (Exception error) { Probe.Fail(error); }
    }

    [PatchFinalizer]
    private static void Finalizer(AbstractOperation __instance, Exception __exception)
    {
        if (__exception == null) return;
        try { HeadgearDiagnostics.OperationException(__instance, __exception); }
        catch (Exception error) { Probe.Fail(error); }
    }
}
