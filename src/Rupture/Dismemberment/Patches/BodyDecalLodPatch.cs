using System;
using System.Reflection;
using Rupture.Dismemberment.Classes.Limbs;
using Rupture.Hooks;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Rupture.Dismemberment.Patches;

/// <summary>Lets EFT's painter paint body meshes that are culled at the moment of the hit.</summary>
internal sealed class BodyDecalEligibilityPatch : RupturePatch
{
    private static readonly HookProbe Probe = new HookProbe(nameof(BodyDecalEligibilityPatch));

    protected override MethodBase GetTargetMethod() =>
        Target(typeof(TextureDecalsPainter), nameof(TextureDecalsPainter.IsCorrectRenderer), typeof(Renderer));

    [PatchPrefix]
    private static bool Prefix(Renderer objRenderer, ref bool __result)
    {
        Probe.Hit();
        try
        {
            if (objRenderer == null) { __result = false; return false; }
            if (!(objRenderer is SkinnedMeshRenderer) || objRenderer.isVisible) return true;
            __result = BodyDecalRendering.CanPaint(objRenderer);
            return false;
        }
        catch (Exception exception)
        {
            Probe.Fail(exception);
            return true;
        }
    }
}

/// <summary>
/// Paints an off-screen skinned mesh from a baked pose. The draw call inside EFT's method cannot be replaced on its own,
/// so for those meshes this is EFT's whole <c>TextureDecalsPainter.DrawDecal(Renderer)</c> with that one call changed;
/// re-check it against the game after updates.
/// </summary>
internal sealed class BodyDecalDrawPatch : RupturePatch
{
    private static readonly HookProbe Probe = new HookProbe(nameof(BodyDecalDrawPatch));
    private static readonly int DecalsTexture = Shader.PropertyToID("_DecalsTex");
    private static readonly int DecalPower = Shader.PropertyToID("_DecalPower");
    private static readonly int ObjectDecalTexture = Shader.PropertyToID("_ObjectDecalTexture");

    protected override MethodBase GetTargetMethod() =>
        Target(typeof(TextureDecalsPainter), nameof(TextureDecalsPainter.DrawDecal), typeof(Renderer));

    [PatchPrefix]
    private static bool Prefix(TextureDecalsPainter __instance, Renderer objRenderer)
    {
        Probe.Hit();
        try
        {
            if (!BodyDecalRendering.IsAlive(objRenderer)) return false;
            if (!(objRenderer is SkinnedMeshRenderer skin) || skin.isVisible || skin.sharedMesh == null) return true;
            var renderers = __instance._renderers;
            if (!renderers.TryGetValue(objRenderer, out RenderTexture texture))
            {
                texture = __instance._texturesPool.Withdraw();
                Material material = objRenderer.material;
                material.SetTexture(DecalsTexture, texture);
                material.SetFloat(DecalPower, 1f);
                renderers.Add(objRenderer, texture);
            }
            var buffer = __instance._buffer;
            buffer.Clear();
            buffer.SetRenderTarget(__instance._renderTargetTex);
            buffer.ClearRenderTarget(true, true, new Color(0f, 0f, 0f, 0f));
            BodyDecalRendering.DrawRenderer(buffer, objRenderer, __instance._drawInterceptionMaterial);
            __instance._screenToTexMaterial.SetTexture(ObjectDecalTexture, texture);
            buffer.Blit(__instance._renderTargetTex, __instance._tmpTex, __instance._screenToTexMaterial);
            buffer.Blit(__instance._tmpTex, texture);
            Graphics.ExecuteCommandBuffer(buffer);
            return false;
        }
        catch (Exception exception)
        {
            Probe.Fail(exception);
            return true;
        }
    }
}
