using System;
using System.Reflection;
using Rupture.Dismemberment.Classes.BloodStreams;
using Rupture.Hooks;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using BodyRendererList = Il2CppSystem.Collections.Generic.List<BodyRenderer>;

namespace Rupture.Dismemberment.Patches;

/// <summary>
/// Routes body paint to <see cref="BodyWoundSystem"/>. Every caller, including HollywoodFX, goes through this one method of
/// EFT's painter, so renderers taken here never get a decal texture.
/// </summary>
internal sealed class BodyWoundPaintPatch : RupturePatch
{
    private static readonly HookProbe Probe = new HookProbe(nameof(BodyWoundPaintPatch));

    protected override MethodBase GetTargetMethod() => Target(typeof(TextureDecalsPainter), nameof(TextureDecalsPainter.DrawDecal),
        typeof(BodyRendererList), typeof(Vector3), typeof(Vector3));

    /// <summary>Skips EFT's method only when nothing is left for it to paint.</summary>
    [PatchPrefix]
    private static bool Prefix(ref BodyRendererList __0, Vector3 __1, Vector3 __2)
    {
        Probe.Hit();
        try
        {
            __0 = BodyWoundSystem.TakePaint(__0, __1, __2);
            return __0 == null || __0.Count > 0;
        }
        catch (Exception exception)
        {
            Probe.Fail(exception);
            return true;
        }
    }
}
