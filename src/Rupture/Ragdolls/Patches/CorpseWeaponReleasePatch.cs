using System;
using System.Reflection;
using SPTushonka.Reflection.Patching;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;

namespace Rupture.Ragdolls.Patches;

internal sealed class CorpseWeaponReleasePatch : RupturePatch
{
    private static readonly HookProbe Probe = new HookProbe(nameof(CorpseWeaponReleasePatch));

    protected override MethodBase GetTargetMethod() =>
        Target(typeof(EFT.Interactive.CorpseRagdoll), nameof(EFT.Interactive.CorpseRagdoll.ClearWeapon));

    // Stop presenting the old world pose before EFT destroys/recycles its body.
    [PatchPrefix]
    private static void Prefix(EFT.Interactive.CorpseRagdoll __instance)
    {
        Probe.Hit();
        try { ShadowRagdollWorld.ReleaseWeapon(__instance); }
        catch (Exception exception) { Probe.Fail(exception); }
    }
}
