using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Rupture.Dismemberment.Classes.BloodStreams;

namespace Rupture.Dismemberment.Patches;

/// <summary>
/// Caps the resolution of EFT's per-renderer body decal textures. EFT's prefab uses 256²; HollywoodFX raises
/// it to 1024² in an <c>Effects.Awake</c> prefix, which costs 4 MiB per painted renderer and 512 MiB for the
/// 128 textures the painter creates up front.
/// </summary>
/// <remarks>
/// The size is clamped both before the painter allocates its pool and before every single texture, so the cap
/// holds whether another mod writes the size before or after the painter's own Awake. The number of textures created
/// up front drops when <see cref="BodyWoundSystem"/> draws the wounds; the pool still grows on demand.
/// </remarks>
internal static class BodyDecalResolutionPatch
{
    private const int StockPoolSize = 128;
    private const int ReducedPoolSize = 16;
    private static readonly Harmony Patches = new Harmony(PluginInfo.Guid + ".bodydecalresolution");

    internal static void Install()
    {
        try
        {
            var prefix = new HarmonyMethod(typeof(BodyDecalResolutionPatch), nameof(ApplyLimit));
            Patches.Patch(AccessTools.Method(typeof(TextureDecalsPainter), nameof(TextureDecalsPainter.Awake)), prefix: prefix);
            Patches.Patch(AccessTools.Method(typeof(TextureDecalsPainter), nameof(TextureDecalsPainter.CreateDecalTexture)), prefix: prefix);
        }
        catch (Exception exception)
        {
            Patches.UnpatchSelf();
            RupturePlugin.Log.InitializationWarning("Body decal resolution cap unavailable; texture size is left unchanged: " + exception.Message);
            return;
        }
        try
        {
            Patches.Patch(AccessTools.Method(typeof(TextureDecalsPainter), nameof(TextureDecalsPainter.Awake)),
                transpiler: new HarmonyMethod(typeof(BodyDecalResolutionPatch), nameof(ReplacePoolSize)));
        }
        catch (Exception exception)
        {
            RupturePlugin.Log.InitializationWarning("EFT still creates 128 body decal textures up front: " + exception.Message);
        }
    }

    internal static void Shutdown() => Patches.UnpatchSelf();

    internal static IEnumerable<CodeInstruction> ReplacePoolSize(IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> result = instructions.ToList();
        CodeInstruction[] sizes = result.Where(instruction => instruction.LoadsConstant(StockPoolSize)).ToArray();
        if (sizes.Length != 1) throw new InvalidOperationException("Expected one pool size in TextureDecalsPainter.Awake, found " + sizes.Length + ".");
        sizes[0].opcode = OpCodes.Call;
        sizes[0].operand = typeof(BodyDecalResolutionPatch).GetMethod(nameof(PoolSize), BindingFlags.Static | BindingFlags.NonPublic);
        return result;
    }

    private static int PoolSize() => BodyWoundSystem.IsAvailable ? ReducedPoolSize : StockPoolSize;

    private static void ApplyLimit(TextureDecalsPainter __instance) =>
        Clamp(__instance, RuptureConfiguration.MaxBodyDecalResolution.Value);

    /// <summary>Lowers the painter's texture size to <paramref name="limit"/>; never raises it.</summary>
    internal static void Clamp(TextureDecalsPainter painter, int limit)
    {
        if ((int)painter._renderTexDimension > limit) painter._renderTexDimension = (PowOfTwoDimensions)limit;
    }
}
