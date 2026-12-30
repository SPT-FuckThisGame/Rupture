using System;
using System.Runtime.CompilerServices;
using SPTushonka.Reflection.Patching;

namespace Rupture.Hooks;

/// <summary>The patches of one feature. They are applied and removed together, so a failed start leaves nothing behind.</summary>
internal sealed class HookSet
{
    private readonly string _feature;
    private readonly ModulePatch[] _patches;

    private HookSet(string feature, ModulePatch[] patches)
    {
        _feature = feature;
        _patches = patches;
    }

    /// <summary>Applies every patch, or none: on failure the applied ones are removed, one error is logged and null is returned.</summary>
    /// <param name="consequence">What the player loses when the feature stays off.</param>
    internal static HookSet TryStart(string feature, string consequence, Func<ModulePatch[]> create)
    {
        HookSet set = null;
        try
        {
            set = new HookSet(feature, create());
            foreach (ModulePatch patch in set._patches)
            {
                // Creates the patch's probe now, so that a hook which never runs is still listed.
                RuntimeHelpers.RunClassConstructor(patch.GetType().TypeHandle);
                patch.Enable();
            }
            return set;
        }
        catch (Exception exception)
        {
            RupturePlugin.Log.InitializationWarning($"{feature} is off: {consequence} {exception}");
            set?.Stop();
            return null;
        }
    }

    internal void Stop()
    {
        foreach (ModulePatch patch in _patches)
        {
            // Without a target nothing was applied, and Disable would throw.
            if (patch.TargetMethod == null) continue;
            try { patch.Disable(); }
            catch (Exception exception) { RupturePlugin.Log.LogError($"Could not remove {patch.GetType().Name} of {_feature}: {exception}"); }
        }
    }
}
