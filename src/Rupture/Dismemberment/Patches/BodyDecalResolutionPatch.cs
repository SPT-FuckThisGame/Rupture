using System;
using System.Reflection;
using Rupture.Dismemberment.Classes.BloodStreams;
using Rupture.Hooks;
using SPTushonka.Reflection.Patching;

namespace Rupture.Dismemberment.Patches;

/// <summary>
/// Caps the resolution of EFT's per-renderer body decal textures. EFT's prefab uses 256²; HollywoodFX raises
/// it to 1024² in an <c>Effects.Awake</c> prefix, which costs 4 MiB per painted renderer and 512 MiB for the
/// 128 textures the painter creates up front.
/// </summary>
/// <remarks>
/// The size is clamped both before the painter allocates its pool and before every single texture
/// (<see cref="BodyDecalTextureSizePatch"/>), so the cap holds whether another mod writes the size before or after the
/// painter's own Awake. When <see cref="BodyWoundSystem"/> draws the wounds, the textures created up front are cut down
/// right after Awake; the pool still grows on demand. The count is a constant inside EFT's code, so it cannot be
/// lowered before they are created.
/// </remarks>
internal sealed class BodyDecalResolutionPatch : RupturePatch
{
    private const int ReducedPoolSize = 16;
    private static readonly HookProbe Probe = new HookProbe(nameof(BodyDecalResolutionPatch));

    protected override MethodBase GetTargetMethod() =>
        Target(typeof(TextureDecalsPainter), nameof(TextureDecalsPainter.Awake));

    [PatchPrefix]
    private static void Prefix(TextureDecalsPainter __instance)
    {
        Probe.Hit();
        try { Clamp(__instance, RuptureConfiguration.MaxBodyDecalResolution.Value); }
        catch (Exception exception) { Probe.Fail(exception); }
    }

    [PatchPostfix]
    private static void Postfix(TextureDecalsPainter __instance)
    {
        try
        {
            if (!BodyWoundSystem.IsAvailable) return;
            var pool = __instance._texturesPool._pool;
            while (pool.Count > ReducedPoolSize) __instance.DestroyDecalTexture(pool.Dequeue());
        }
        catch (Exception exception) { Probe.Fail(exception); }
    }

    /// <summary>Lowers the painter's texture size to <paramref name="limit"/>; never raises it.</summary>
    internal static void Clamp(TextureDecalsPainter painter, int limit)
    {
        if ((int)painter._renderTexDimension > limit) painter._renderTexDimension = (PowOfTwoDimensions)limit;
    }
}

internal sealed class BodyDecalTextureSizePatch : RupturePatch
{
    private static readonly HookProbe Probe = new HookProbe(nameof(BodyDecalTextureSizePatch));

    protected override MethodBase GetTargetMethod() =>
        Target(typeof(TextureDecalsPainter), nameof(TextureDecalsPainter.CreateDecalTexture));

    [PatchPrefix]
    private static void Prefix(TextureDecalsPainter __instance)
    {
        Probe.Hit();
        try { BodyDecalResolutionPatch.Clamp(__instance, RuptureConfiguration.MaxBodyDecalResolution.Value); }
        catch (Exception exception) { Probe.Fail(exception); }
    }
}
