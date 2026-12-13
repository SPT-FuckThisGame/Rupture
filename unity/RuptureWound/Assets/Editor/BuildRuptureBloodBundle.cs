using System;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds <c>rupture-blood.bundle</c> (the procedural environment blood shader) in the fixture
/// project that just verified it, reopens it, and writes a verification record that ties the
/// bundle hash to the shader source hash.
/// </summary>
public static class BuildRuptureBloodBundle
{
    private const string ShaderAssetPath = "Assets/Rupture/ProceduralBlood.shader";
    private const string ShaderName = "Rupture/ProceduralBlood";
    private const string BundleFileName = "rupture-blood.bundle";

    [Serializable]
    private sealed class Verification
    {
        public string bundle;
        public string sha256;
        public string unityVersion;
        public string verifiedUtc;
        public string shader;
        public string shaderSourceSha256;
    }

    public static void Build()
    {
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderAssetPath);
        if (shader == null) throw new FileNotFoundException("Procedural blood shader was not found.", ShaderAssetPath);
        if (ShaderUtil.ShaderHasError(shader)) throw new InvalidOperationException(ShaderName + " has compile errors.");

        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        string outputDirectory = Path.Combine(projectRoot, "AssetBundles");
        Directory.CreateDirectory(outputDirectory);
        AssetBundleManifest manifest = BuildPipeline.BuildAssetBundles(
            outputDirectory,
            new[] { new AssetBundleBuild { assetBundleName = BundleFileName, assetNames = new[] { ShaderAssetPath } } },
            BuildAssetBundleOptions.ForceRebuildAssetBundle | BuildAssetBundleOptions.ChunkBasedCompression,
            BuildTarget.StandaloneWindows64);
        string bundlePath = Path.Combine(outputDirectory, BundleFileName);
        if (manifest == null || !File.Exists(bundlePath)) throw new InvalidOperationException("Unity did not produce " + BundleFileName + ".");

        AssetBundle bundle = AssetBundle.LoadFromFile(bundlePath);
        if (bundle == null) throw new InvalidDataException("Unity produced a bundle that cannot be reopened: " + bundlePath);
        try
        {
            Shader[] shaders = bundle.LoadAllAssets<Shader>();
            if (bundle.GetAllAssetNames().Length != 1 || shaders.Length != 1 || shaders[0] == null || shaders[0].name != ShaderName)
                throw new InvalidDataException(BundleFileName + " must contain exactly " + ShaderName + ".");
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
            shader = ShaderName,
            shaderSourceSha256 = Sha256(File.ReadAllBytes(Path.Combine(projectRoot, ShaderAssetPath)))
        }, true));
        Debug.Log("Built and verified " + bundlePath);
    }

    private static string Sha256(byte[] bytes)
    {
        using (SHA256 sha256 = SHA256.Create()) return BitConverter.ToString(sha256.ComputeHash(bytes)).Replace("-", string.Empty);
    }
}
