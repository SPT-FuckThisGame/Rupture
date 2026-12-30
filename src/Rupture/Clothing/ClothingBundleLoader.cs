using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Comfort.Common;
using Diz.Resources;
using EFT;
using EFT.Customization;
using Rupture.Hooks;
using SPTushonka.Custom.Utils;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using Il2CppTask = Il2CppSystem.Threading.Tasks.Task;

namespace Rupture.Clothing
{
    /// <summary>
    /// Makes the meshes of clothing and heads readable while EFT loads them, so they can be cut. Only requested bundles are
    /// opened, and the files stay as they are. All members run on Unity's main thread; decoding and rewriting do not.
    /// </summary>
    internal static class ClothingBundleLoader
    {
        private static readonly Dictionary<string, EasyBundle> Bundles = new Dictionary<string, EasyBundle>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Task<byte[]>> Preparing = new Dictionary<string, Task<byte[]>>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> Wrapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly SemaphoreSlim RewriteSlot = new SemaphoreSlim(1, 1);
        private static CustomizationSolver _catalog;
        private static ClothingBundleRequests _requests;

        internal static void Install()
        {
            if (MultiplayerRuntime.Current.IsHeadless) return;
            ClothingBundleDecompression.Initialize(WoundResources.PluginRoot, message => RupturePlugin.Log.LogWarning(message));
            HookSet hooks = HookSet.TryStart("Mesh readability loader", "clothing and heads cannot be cut.",
                () => new ModulePatch[] { new EasyBundleCreatedPatch(), new EasyBundleLoadPatch(), new AssetBundleFilePatch() });
            if (hooks != null) RupturePlugin.Log.Initialization("Mesh readability loader installed; bundle files and download caches are unchanged.");
        }

        internal static void Register(EasyBundle bundle)
        {
            string key = bundle.Key;
            Bundles[key] = bundle;
            Wrapped.Remove(key);
        }

        internal static void BeforeLoad(EasyBundle bundle)
        {
            string key = bundle.Key;
            ClothingBundleRequests requests = Requests();
            if (requests == null || !requests.Concerns(key)) return;
            // Registers the wait before EFT gets to the bundle's file.
            requests.RequestFor(key);
            if (!Wrapped.Add(key)) return;
            Il2CppSystem.Func<string, Il2CppTask> validate = bundle._bundleCheck;
            bundle._bundleCheck = (Func<string, Il2CppTask>)(checkedKey => ValidateAndPrepare(validate, checkedKey, bundle).ToIl2Cpp());
        }

        private static async Task ValidateAndPrepare(Il2CppSystem.Func<string, Il2CppTask> validate, string key, EasyBundle bundle)
        {
            if (validate != null) await validate.Invoke(key).AsManaged();
            await Prepare(bundle);
        }

        private static ClothingBundleRequests Requests()
        {
            CustomizationSolver catalog = Singleton<CustomizationSolver>.Instance;
            if (catalog == null) return null;
            if (_catalog != null && catalog.Pointer == _catalog.Pointer) return _requests;

            var roots = new List<string>();
            foreach (CustomizationClothing template in catalog.ClothingTemplates)
                if (template.BodyPart == EBodyModelPart.Body || template.BodyPart == EBodyModelPart.Feet || template.BodyPart == EBodyModelPart.Head)
                    AddRoot(roots, template.Prefab);
            foreach (CustomizationHead template in catalog._headTemplates.Values) AddRoot(roots, template.Prefab);

            var sources = new Dictionary<string, ClothingBundleSource>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in roots) AddSource(root, sources);
            _requests = new ClothingBundleRequests(roots, sources, message =>
            {
                if (message.StartsWith("Requested clothing discovery failed:", StringComparison.Ordinal)) RupturePlugin.Log.LogWarning(message);
                else RupturePlugin.Log.LogInfo(message);
            });
            _catalog = catalog;
            return _requests;
        }

        private static void AddRoot(List<string> roots, ResourceKey prefab)
        {
            string path = prefab?.path;
            if (!string.IsNullOrEmpty(path)) roots.Add(path);
        }

        private static void AddSource(string key, Dictionary<string, ClothingBundleSource> sources)
        {
            if (sources.ContainsKey(key) || !Bundles.TryGetValue(key, out EasyBundle bundle)) return;
            var dependencies = new List<string>();
            if (bundle.DependencyKeys != null)
                foreach (string dependency in bundle.DependencyKeys) dependencies.Add(dependency);
            sources.Add(key, new ClothingBundleSource { Key = key, Path = FilePath(bundle), Dependencies = dependencies.ToArray() });
            foreach (string dependency in dependencies) AddSource(dependency, sources);
        }

        /// <summary>The bundle and everything it depends on, itself first; empty for a bundle the game never announced.</summary>
        internal static ClothingBundleSource[] SourcesFor(string key)
        {
            var sources = new Dictionary<string, ClothingBundleSource>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(key)) AddSource(key, sources);
            var ordered = new ClothingBundleSource[sources.Count];
            sources.Values.CopyTo(ordered, 0);
            return ordered;
        }

        /// <summary>The file SPT will load for this bundle. SPT only redirects a bundle when its load starts, too late for its dependents.</summary>
        private static string FilePath(EasyBundle bundle)
        {
            if (!BundleManager.Bundles.TryGetValue(bundle.Key, out var replacement)) return bundle._path;
            string path = BundleManager.GetBundleFilePath(replacement);
            return System.IO.File.Exists(path) ? path : bundle._path;
        }

        private static async Task Prepare(EasyBundle bundle)
        {
            string key = bundle.Key, path = bundle._path;
            try
            {
                ClothingBundleTarget target = await Requests().TargetFor(key);
                if (target == null) return;
                if (!Preparing.TryGetValue(path, out Task<byte[]> task)) Preparing.Add(path, task = RewriteBounded(target));
                var timer = Stopwatch.StartNew();
                byte[] bytes = await task;
                PreparedClothingBundles.Stage(path, bytes);
                RupturePlugin.Log.LogInfo($"Mesh readability prepared: {key}, meshes={target.Meshes.Count}, bytes={bytes.Length}, waitMs={timer.Elapsed.TotalMilliseconds:F1}.");
            }
            catch (Exception exception)
            {
                PreparedClothingBundles.Discard(path);
                RupturePlugin.Log.LogWarning("Mesh readability recovery failed; loading original bundle " + key + ": " + exception);
            }
            finally { Preparing.Remove(path); }
        }

        private static Task<byte[]> RewriteBounded(ClothingBundleTarget target)
        {
            return ClothingBundleWork.RunAsync(async token =>
            {
                await RewriteSlot.WaitAsync(token);
                try { return await Task.Run(() => ClothingBundlePlan.Rewrite(target, token), token); }
                finally { RewriteSlot.Release(); }
            }, TimeSpan.FromSeconds(30), "Clothing rewrite " + target.Source.Key);
        }
    }
}
