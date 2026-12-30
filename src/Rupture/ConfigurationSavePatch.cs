using System;
using System.Reflection;
using BepInEx.Configuration;
using Rupture.Hooks;
using SPTushonka.Reflection.Patching;

namespace Rupture;

internal sealed class ConfigurationSavePatch : RupturePatch
{
    protected override MethodBase GetTargetMethod() => Target(typeof(ConfigFile), nameof(ConfigFile.Save));
    [PatchPrefix]
    private static void Prefix(ConfigFile __instance, out bool __state) => __state = RuptureConfiguration.BeforeSave(__instance);
    [PatchFinalizer]
    private static Exception Finalizer(Exception __exception, bool __state)
    {
        RuptureConfiguration.AfterSave(__state);
        return __exception;
    }
}
