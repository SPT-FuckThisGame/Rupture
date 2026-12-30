using System;
using System.Reflection;
using DeferredDecals;
using Rupture.Hooks;
using SPTushonka.Reflection.Patching;

namespace Rupture.Dismemberment.Patches;

// GameWorld creates a fresh effects prefab. Configure the static pool capacity
// before EFT allocates its managed meshes. Rupture blood emits only through the
// static path (EmitBloodOnEnvironment/EmitBleeding), so the dynamic impact pool
// keeps its serialized size: its per-decal Update, culling and draw costs scale
// linearly with capacity once the ring fills.
internal sealed class DecalCapacityPatch : RupturePatch
{
    /// <summary>EFT's decal meshes have 16-bit indices: 65535 vertices at 24 per decal.</summary>
    internal const int MaximumDecals = 2730;
    private static readonly HookProbe Probe = new HookProbe(nameof(DecalCapacityPatch));

    protected override MethodBase GetTargetMethod() =>
        Target(typeof(DeferredDecalRenderer), nameof(DeferredDecalRenderer.Awake));

    [PatchPrefix]
    private static void Prefix(DeferredDecalRenderer __instance)
    {
        Probe.Hit();
        try
        {
            if (MultiplayerRuntime.Current.IsHeadless || RuptureConfiguration.EnableBloodEffects?.Value != true)
                return;

            // The native emit path uses this capacity as a modulo divisor.
            __instance._maxDecals = Math.Max(1, Math.Min(RuptureConfiguration.MaxDecals.Value, MaximumDecals));
        }
        catch (Exception exception) { Probe.Fail(exception); }
    }
}
