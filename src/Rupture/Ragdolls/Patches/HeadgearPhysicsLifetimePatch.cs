using System;
using System.Reflection;
using EFT.Interactive;
using SPTushonka.Reflection.Patching;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;

namespace Rupture.Ragdolls.Patches;

internal sealed class LootRigidbodyDonePatch : RupturePatch
{
    private static readonly HookProbe Probe = new HookProbe(nameof(LootRigidbodyDonePatch));

    protected override MethodBase GetTargetMethod() => Target(typeof(LootItem), nameof(LootItem.IsRigidbodyDone));

    [PatchPostfix]
    private static void Postfix(LootItem __instance, ref bool __result)
    {
        Probe.Hit();
        try { __result = HeadgearPhysicsLifetime.IsDone(__instance, __result, UnityEngine.Time.time); }
        catch (Exception exception) { Probe.Fail(exception); }
    }
}

internal sealed class ObservedLootRigidbodyDonePatch : RupturePatch
{
    private static readonly HookProbe Probe = new HookProbe(nameof(ObservedLootRigidbodyDonePatch));

    protected override MethodBase GetTargetMethod() => Target(typeof(ObservedLootItem), nameof(LootItem.IsRigidbodyDone));

    [PatchPostfix]
    private static void Postfix(ObservedLootItem __instance, ref bool __result)
    {
        Probe.Hit();
        try { __result = HeadgearPhysicsLifetime.IsDone(__instance, __result, UnityEngine.Time.time); }
        catch (Exception exception) { Probe.Fail(exception); }
    }
}

internal sealed class LootStopPhysicsPatch : RupturePatch
{
    private static readonly HookProbe Probe = new HookProbe(nameof(LootStopPhysicsPatch));

    protected override MethodBase GetTargetMethod() => Target(typeof(LootItem), nameof(LootItem.StopPhysics));

    [PatchPrefix]
    private static void Prefix(LootItem __instance)
    {
        Probe.Hit();
        try { HeadgearPhysicsLifetime.BeforeStop(__instance); }
        catch (Exception exception) { Probe.Fail(exception); }
    }
}
