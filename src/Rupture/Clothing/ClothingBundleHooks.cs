using System;
using System.Collections.Generic;
using System.Reflection;
using Diz.Resources;
using HarmonyLib;
using Rupture.Hooks;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Rupture.Clothing
{
    /// <summary>
    /// Bundles rewritten in memory, waiting for EFT to open them. <see cref="AssetBundleFilePatch"/> hands them out by path.
    /// </summary>
    internal static class PreparedClothingBundles
    {
        private static readonly Dictionary<string, byte[]> Prepared = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        internal static void Stage(string path, byte[] bytes) { lock (Prepared) Prepared[path] = bytes; }
        internal static void Discard(string path) { lock (Prepared) Prepared.Remove(path); }

        internal static bool TryTake(string path, out byte[] bytes)
        {
            lock (Prepared) return Prepared.Remove(path, out bytes);
        }
    }

    /// <summary>Remembers every bundle EFT knows; garments and their dependencies are looked up here once the customization catalog exists.</summary>
    internal sealed class EasyBundleCreatedPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe(nameof(EasyBundleCreatedPatch));

        protected override MethodBase GetTargetMethod() =>
            AccessTools.GetDeclaredConstructors(typeof(EasyBundle)).Find(constructor => constructor.GetParameters().Length == 5) ??
            throw new MissingMethodException("EasyBundle's constructor changed");

        [PatchPostfix]
        private static void Postfix(EasyBundle __instance)
        {
            Probe.Hit();
            try { ClothingBundleLoader.Register(__instance); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    /// <summary>
    /// Makes a garment's own validation step wait for the rewrite. Runs after SPT's prefix on the same method, which
    /// points the bundle at the file of the mod that replaces or adds it.
    /// </summary>
    internal sealed class EasyBundleLoadPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe(nameof(EasyBundleLoadPatch));

        protected override MethodBase GetTargetMethod() => Target(typeof(EasyBundle), nameof(EasyBundle.Load));

        [PatchPrefix]
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(EasyBundle __instance)
        {
            Probe.Hit();
            try { ClothingBundleLoader.BeforeLoad(__instance); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    /// <summary>Opens the rewritten copy instead of the file. EFT calls this private method directly, past the public overloads.</summary>
    internal sealed class AssetBundleFilePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe(nameof(AssetBundleFilePatch));

        protected override MethodBase GetTargetMethod() =>
            Target(typeof(AssetBundle), nameof(AssetBundle.LoadFromFileAsync_Internal), typeof(string), typeof(uint), typeof(ulong));

        [PatchPrefix]
        private static bool Prefix(string path, ref AssetBundleCreateRequest __result)
        {
            Probe.Hit();
            try
            {
                if (!PreparedClothingBundles.TryTake(path, out byte[] bytes)) return true;
                __result = AssetBundle.LoadFromMemoryAsync(bytes);
                return false;
            }
            catch (Exception exception)
            {
                Probe.Fail(exception);
                return true;
            }
        }
    }
}
