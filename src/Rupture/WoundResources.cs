using System;
using System.Collections.Generic;
using System.IO;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace Rupture;

// Plugin-owned, explicit resource lifetime. Never discover or open unrelated bundles.
internal static class WoundResources
{
    internal static string PluginRoot => Path.Combine(BepInEx.Paths.PluginPath, "rupture");
    /// <summary>Shipped bundles, loaded in order, with what is lost when one is missing.</summary>
    private static readonly string[] BundleNames = { "rupture-wound.bundle", "rupture-blood.bundle" };
    private static readonly string[] BundleFeatures = { "procedural surfaces are", "procedural blood on floors, walls and bodies is" };
    private static readonly Dictionary<string, Shader> Shaders = new Dictionary<string, Shader>();
    private static readonly Dictionary<string, ComputeShader> ComputeShaders = new Dictionary<string, ComputeShader>();
    private static readonly List<AssetBundle> Bundles = new List<AssetBundle>(2);
    private static int _next;
    private static bool _stopped;
    internal static bool IsLoading { get; private set; }

    internal static void Load()
    {
        if (MultiplayerRuntime.Current.IsHeadless || Bundles.Count != 0 || IsLoading) return;
        _stopped = false;
        IsLoading = true;
        _next = 0;
        LoadNext();
    }

    private static void LoadNext()
    {
        while (_next < BundleNames.Length)
        {
            int index = _next++;
            string path = Path.Combine(PluginRoot, BundleNames[index]);
            if (!File.Exists(path))
            {
                RupturePlugin.Log.InitializationWarning($"Rupture bundle {BundleNames[index]} is missing; {BundleFeatures[index]} unavailable.");
                continue;
            }
            AssetBundleCreateRequest request = AssetBundle.LoadFromFileAsync(path);
            request.completed += (Action<AsyncOperation>)Complete;
            return;
        }
        IsLoading = false;
    }

    private static void Complete(AsyncOperation operation)
    {
        AssetBundle bundle = operation.Cast<AssetBundleCreateRequest>().assetBundle;
        if (_stopped)
        {
            // Shut down while loading: release what finished and stop the chain.
            if (bundle != null) bundle.Unload(false);
            IsLoading = false;
            return;
        }
        int index = _next - 1;
        if (bundle == null)
        {
            RupturePlugin.Log.InitializationWarning($"Rupture bundle {BundleNames[index]} failed to load; {BundleFeatures[index]} unavailable.");
        }
        else
        {
            Bundles.Add(bundle);
            foreach (UnityEngine.Object asset in bundle.LoadAllAssets(Il2CppType.Of<Shader>()))
                if (asset != null) Shaders[asset.name] = asset.Cast<Shader>();
            foreach (UnityEngine.Object asset in bundle.LoadAllAssets(Il2CppType.Of<ComputeShader>()))
                if (asset != null) ComputeShaders[asset.name] = asset.Cast<ComputeShader>();
        }
        LoadNext();
    }

    internal static Shader GetShader(string name) => Shaders.TryGetValue(name, out Shader shader) ? shader : null;
    internal static ComputeShader GetComputeShader(string name) => ComputeShaders.TryGetValue(name, out ComputeShader shader) ? shader : null;

    internal static void Shutdown()
    {
        _stopped = true;
        Shaders.Clear();
        ComputeShaders.Clear();
        // Materials are destroyed by their owning systems before this call.
        // Do not invalidate assets still awaiting Unity's deferred Destroy pass.
        // When the game quits, EFT has already unloaded every bundle; a second Unload throws and would end our shutdown here.
        foreach (AssetBundle bundle in Bundles)
            if (bundle != null) bundle.Unload(false);
        Bundles.Clear();
    }
}
