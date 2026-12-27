using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds <c>rupture-blood.bundle</c> (the environment blood and body wound shaders) in the fixture
/// project that just verified the environment blood, reopens it, and writes a verification record
/// that ties the bundle hash to the shader source hashes.
/// </summary>
public static class BuildRuptureBloodBundle
{
    private static readonly string[] ShaderAssetPaths =
    {
        "Assets/Rupture/ProceduralBlood.shader", "Assets/Rupture/BodyWounds.shader", "Assets/Rupture/BodyWoundSheet.shader"
    };
    private const string BundleFileName = "rupture-blood.bundle";

    [Serializable]
    private sealed class ShaderSource
    {
        public string name;
        public string file;
        public string sourceSha256;
    }

    [Serializable]
    private sealed class Verification
    {
        public string bundle;
        public string sha256;
        public string unityVersion;
        public string verifiedUtc;
        public ShaderSource[] shaders;
    }

    public static void Build()
    {
        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        ShaderSource[] sources = ShaderAssetPaths.Select(path =>
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            if (shader == null) throw new FileNotFoundException("Blood shader was not found.", path);
            if (ShaderUtil.ShaderHasError(shader)) throw new InvalidOperationException(shader.name + " has compile errors.");
            return new ShaderSource { name = shader.name, file = Path.GetFileName(path), sourceSha256 = Sha256(File.ReadAllBytes(Path.Combine(projectRoot, path))) };
        }).ToArray();
        string outputDirectory = Path.Combine(projectRoot, "AssetBundles");
        Directory.CreateDirectory(outputDirectory);
        AssetBundleManifest manifest = BuildPipeline.BuildAssetBundles(
            outputDirectory,
            new[] { new AssetBundleBuild { assetBundleName = BundleFileName, assetNames = ShaderAssetPaths } },
            BuildAssetBundleOptions.ForceRebuildAssetBundle | BuildAssetBundleOptions.ChunkBasedCompression,
            BuildTarget.StandaloneWindows64);
        string bundlePath = Path.Combine(outputDirectory, BundleFileName);
        if (manifest == null || !File.Exists(bundlePath)) throw new InvalidOperationException("Unity did not produce " + BundleFileName + ".");

        AssetBundle bundle = AssetBundle.LoadFromFile(bundlePath);
        if (bundle == null) throw new InvalidDataException("Unity produced a bundle that cannot be reopened: " + bundlePath);
        try
        {
            Shader[] shaders = bundle.LoadAllAssets<Shader>();
            string[] expected = sources.Select(source => source.name).ToArray();
            if (bundle.GetAllAssetNames().Length != expected.Length || shaders.Length != expected.Length || shaders.Any(shader => shader == null || !expected.Contains(shader.name)))
                throw new InvalidDataException(BundleFileName + " must contain exactly " + string.Join(", ", expected) + ".");
        }
        finally
        {
            bundle.Unload(false);
        }

        File.WriteAllText(bundlePath + ".verification.json", JsonUtility.ToJson(new Verification
        {
            bundle = BundleFileName,
            sha256 = Sha256(File.ReadAllBytes(bundlePath)),
            unityVersion = Application.unityVersion,
            verifiedUtc = DateTime.UtcNow.ToString("O"),
            shaders = sources
        }, true));
        Debug.Log("Built and verified " + bundlePath);
    }

    private static string Sha256(byte[] bytes)
    {
        using (SHA256 sha256 = SHA256.Create()) return BitConverter.ToString(sha256.ComputeHash(bytes)).Replace("-", string.Empty);
    }
}
