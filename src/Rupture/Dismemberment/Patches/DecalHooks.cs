using Rupture.Dismemberment.Classes.Limbs;
using Rupture.Hooks;
using SPTushonka.Reflection.Patching;

namespace Rupture.Dismemberment.Patches;

/// <summary>Installs and removes every hook on EFT's decal painting.</summary>
internal static class DecalHooks
{
    private static HookSet _capacity, _lod, _resolution, _paint, _bleeding;

    internal static void Install()
    {
        _capacity = HookSet.TryStart("Blood decal capacity", "EFT keeps its own ground decal limit.",
            () => new ModulePatch[] { new DecalCapacityPatch() });
        // All or nothing: hidden meshes must not be admitted unless they can also be drawn.
        _lod = HookSet.TryStart("Body decal LOD integration", "EFT's painter skips off-screen bodies.",
            () => new ModulePatch[] { new BodyDecalDrawPatch(), new BodyDecalEligibilityPatch() });
        if (_lod != null) BodyDecalRendering.ReportFailure = message => RupturePlugin.Log.LogWarning(message);
        _resolution = HookSet.TryStart("Body decal resolution cap", "texture size is left unchanged and EFT keeps all its body decal textures.",
            () => new ModulePatch[] { new BodyDecalResolutionPatch(), new BodyDecalTextureSizePatch() });
        if (!MultiplayerRuntime.Current.IsHeadless)
            _paint = HookSet.TryStart("Body paint hook", "EFT's painter also paints procedural wounds.",
                () => new ModulePatch[] { new BodyWoundPaintPatch() });
        _bleeding = HookSet.TryStart("Heavy bleeding wounds", "new bleeding wounds are not anchored where the hit landed.",
            () => new ModulePatch[] { new HeavyBleedingPatch() });
    }

    internal static void Shutdown()
    {
        _bleeding?.Stop();
        _paint?.Stop();
        _resolution?.Stop();
        _lod?.Stop();
        _capacity?.Stop();
        _capacity = _lod = _resolution = _paint = _bleeding = null;
        BodyDecalRendering.Reset();
        BodyDecalRendering.ReportFailure = null;
    }
}
