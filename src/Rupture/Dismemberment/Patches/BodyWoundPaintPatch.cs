using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Rupture.Dismemberment.Classes.BloodStreams;

namespace Rupture.Dismemberment.Patches;

/// <summary>
/// Routes body paint to <see cref="BodyWoundSystem"/>. Every caller, including HollywoodFX, goes through this one method of
/// EFT's painter, so renderers taken here never get a decal texture.
/// </summary>
internal static class BodyWoundPaintPatch
{
    private static readonly Harmony Patches = new Harmony(PluginInfo.Guid + ".bodywounds");

    internal static void Install()
    {
        try
        {
            Patches.Patch(AccessTools.Method(typeof(TextureDecalsPainter), nameof(TextureDecalsPainter.DrawDecal),
                new[] { typeof(List<BodyRenderer>), typeof(Vector3), typeof(Vector3) }), prefix: new HarmonyMethod(typeof(BodyWoundPaintPatch), nameof(Take)));
        }
        catch (Exception exception)
        {
            Patches.UnpatchSelf();
            RupturePlugin.Log.InitializationWarning("Body paint hook unavailable; EFT's painter also paints procedural wounds: " + exception.Message);
        }
    }

    internal static void Shutdown() => Patches.UnpatchSelf();

    /// <summary>Skips EFT's method only when nothing is left for it to paint.</summary>
    private static bool Take(ref List<BodyRenderer> __0, Vector3 __1, Vector3 __2)
    {
        __0 = BodyWoundSystem.TakePaint(__0, __1, __2);
        return __0 == null || __0.Count > 0;
    }
}
