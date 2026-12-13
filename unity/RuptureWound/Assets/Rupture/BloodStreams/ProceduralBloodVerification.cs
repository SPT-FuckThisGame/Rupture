#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Rupture.Dismemberment.Classes.BloodStreams;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Rupture.UnityPreview.BloodStreams
{
/// <summary>
/// Batch verification and captures for <c>Rupture/ProceduralBlood</c> in the fixture scene.
/// Writes JPEG captures per view and time plus <c>BloodVerification/verification.json</c>
/// next to the project's Assets folder, and exits non-zero when a check fails.
/// </summary>
public static class ProceduralBloodVerification
{
    private const int Width = 960;
    private const int Height = 540;
    private const int ChangedThreshold = 6;
    private static readonly float[] Times = { 0.05f, 2f, 8f, 22f, 45f, 120f, 900f };

    [Serializable]
    private sealed class Capture
    {
        public string view;
        public float time;
        public string variant;
        public int changedPixels;
        public float meanLuminance;
        public float meanRedness;
    }

    [Serializable]
    private sealed class Check
    {
        public string name;
        public bool passed;
        public string detail;
    }

    [Serializable]
    private sealed class Report
    {
        public string generatedUtc;
        public string unityVersion;
        public string graphicsDevice;
        public string colorSpace;
        public int stains;
        public bool passed;
        public List<Check> checks = new List<Check>();
        public List<Capture> captures = new List<Capture>();
    }

    [MenuItem("Tools/Rupture/Run Procedural Blood Verification")]
    public static void RunBatch()
    {
        string output = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "BloodVerification");
        Directory.CreateDirectory(output);
        foreach (string stale in Directory.GetFiles(output)) File.Delete(stale);
        var report = new Report
        {
            generatedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            unityVersion = Application.unityVersion,
            graphicsDevice = SystemInfo.graphicsDeviceName + " / " + SystemInfo.graphicsDeviceType
        };
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        Shader shader = Shader.Find(BloodSplatRenderer.ShaderName);
        if (shader == null || ShaderUtil.ShaderHasError(shader)) throw new InvalidOperationException(BloodSplatRenderer.ShaderName + " failed to compile.");
        GameObject root = ProceduralBloodScene.Build();
        report.colorSpace = PlayerSettings.colorSpace.ToString();
        var preview = root.GetComponent<ProceduralBloodPreview>();
        Camera camera = root.GetComponentInChildren<Camera>();
        var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
        target.Create();
        camera.targetTexture = target;
        var readback = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
        try
        {
            ProceduralBloodScene.Populate(preview.Renderer);
            report.stains = preview.Renderer.Count;
            var baselines = new Dictionary<string, Color32[]>();
            var results = new Dictionary<string, Capture>();

            foreach (ProceduralBloodScene.View view in ProceduralBloodScene.Views)
            {
                ProceduralBloodScene.Frame(camera, view);
                preview.Suppressed = true;
                Color32[] baseline = Render(camera, readback);
                baselines[view.Name] = baseline;
                preview.Suppressed = false;
                preview.BloodTime = -1f;
                Color32[] dormant = Render(camera, readback);
                int leaked = Measure(baseline, dormant).changedPixels;
                Expect(report, "dormant-" + view.Name, leaked == 0, leaked + " pixels differ with every stain before its spawn time");
                Save(readback, baseline, Path.Combine(output, view.Name + "-baseline.jpg"));

                foreach (float time in Times)
                {
                    preview.BloodTime = time;
                    Color32[] pixels = Render(camera, readback);
                    Capture capture = Measure(baseline, pixels);
                    capture.view = view.Name;
                    capture.time = time;
                    capture.variant = "hdr";
                    report.captures.Add(capture);
                    results[Key(view.Name, time, "hdr")] = capture;
                    Save(readback, pixels, Path.Combine(output, view.Name + "-t" + time.ToString("000.##", CultureInfo.InvariantCulture) + ".jpg"));
                }
            }

            ProceduralBloodScene.View poolView = Array.Find(ProceduralBloodScene.Views, view => view.Name == "pool");
            ProceduralBloodScene.Frame(camera, poolView);
            preview.ThermalVision = true;
            foreach (float time in new[] { 45f, 900f })
            {
                preview.BloodTime = time;
                Color32[] pixels = Render(camera, readback);
                Capture capture = Measure(baselines["pool"], pixels);
                capture.view = "pool";
                capture.time = time;
                capture.variant = "thermal";
                report.captures.Add(capture);
                results[Key("pool", time, "thermal")] = capture;
                Save(readback, pixels, Path.Combine(output, "pool-thermal-t" + time.ToString("000", CultureInfo.InvariantCulture) + ".jpg"));
            }
            preview.ThermalVision = false;

            camera.allowHDR = false;
            preview.Suppressed = true;
            Color32[] ldrBaseline = Render(camera, readback);
            preview.Suppressed = false;
            preview.BloodTime = 45f;
            Color32[] ldrPixels = Render(camera, readback);
            Capture ldr = Measure(ldrBaseline, ldrPixels);
            ldr.view = "pool";
            ldr.time = 45f;
            ldr.variant = "ldr";
            report.captures.Add(ldr);
            Save(readback, ldrPixels, Path.Combine(output, "pool-ldr-t045.jpg"));
            camera.allowHDR = true;

            // Spatter lands in place: coverage grows over the landing, and pixels covered
            // early stay covered (a pattern that zooms out would leave them behind).
            ProceduralBloodScene.View spatterView = Array.Find(ProceduralBloodScene.Views, view => view.Name == "spatter");
            ProceduralBloodScene.Frame(camera, spatterView);
            Color32[] spatterBaseline = baselines["spatter"];
            float[] landing = { 0.01f, 0.025f, 0.045f, 0.07f, 0.3f };
            var landingMasks = new bool[landing.Length][];
            var landingCounts = new int[landing.Length];
            for (int i = 0; i < landing.Length; i++)
            {
                preview.BloodTime = ProceduralBloodScene.FloorSpatterSpawn + landing[i];
                Color32[] pixels = Render(camera, readback);
                landingMasks[i] = Covered(spatterBaseline, pixels);
                foreach (bool covered in landingMasks[i]) if (covered) landingCounts[i]++;
                Save(readback, pixels, Path.Combine(output, "spatter-landing-" + (landing[i] * 1000f).ToString("000", CultureInfo.InvariantCulture) + "ms.jpg"));
            }
            bool growing = true;
            for (int i = 1; i < landing.Length; i++) growing &= landingCounts[i] > landingCounts[i - 1];
            int kept = 0;
            bool[] first = landingMasks[1], last = landingMasks[landing.Length - 1];
            for (int i = 0; i < first.Length; i++) if (first[i] && last[i]) kept++;
            float keptFraction = landingCounts[1] > 0 ? kept / (float)landingCounts[1] : 0f;
            Expect(report, "spatter-lands-in-place", growing && landingCounts[1] > 200 && keptFraction > 0.9f,
                string.Join(" < ", Array.ConvertAll(landingCounts, count => count.ToString(CultureInfo.InvariantCulture)))
                + " covered pixels at 10/25/45/70/300 ms; " + keptFraction.ToString("P1", CultureInfo.InvariantCulture) + " of the 25 ms coverage still covered at 300 ms");
            ExpectDripsPool(report, shader);

            // Rain: the open-sky half of the fixture washes, the covered half does not.
            Capture RainCapture(string viewName, float time, float rain, float wetness, string variant)
            {
                ProceduralBloodScene.Frame(camera, Array.Find(ProceduralBloodScene.Views, view => view.Name == viewName));
                preview.BloodTime = time;
                preview.RainTime = rain;
                preview.SurfaceWetness = wetness;
                Color32[] pixels = Render(camera, readback);
                Capture capture = Measure(baselines[viewName], pixels);
                capture.view = viewName;
                capture.time = time;
                capture.variant = variant;
                report.captures.Add(capture);
                Save(readback, pixels, Path.Combine(output, viewName + "-" + variant + ".jpg"));
                return capture;
            }
            Capture splats45 = results[Key("splats", 45f, "hdr")];
            Capture diluted = RainCapture("splats", 45f, 100f, 1f, "rain100");
            Capture washed = RainCapture("splats", 45f, 300f, 1f, "rain300");
            Capture sheltered = RainCapture("pool", 45f, 300f, 1f, "rain300");
            Capture rewet = RainCapture("splats", 900f, 0f, 1f, "wet-t900");
            // Spray and smear halos under open-sky rain, for inspection: halos must not end in
            // box faces or droplet grid cells.
            preview.OpenSky = true;
            RainCapture("smear", 45f, 100f, 1f, "rain100");
            RainCapture("spatter", 45f, 100f, 1f, "rain100");
            RainCapture("wall", 45f, 100f, 1f, "rain100");
            preview.OpenSky = false;
            preview.RainTime = 0f;
            preview.SurfaceWetness = 0f;
            Capture dried = results[Key("splats", 900f, "hdr")];
            Expect(report, "rain-dilutes", diluted.changedPixels > 400 && diluted.meanLuminance > splats45.meanLuminance,
                "luminance " + splats45.meanLuminance.ToString("F3", CultureInfo.InvariantCulture) + " dry, "
                + diluted.meanLuminance.ToString("F3", CultureInfo.InvariantCulture) + " after 100 s of rain (" + diluted.changedPixels + " pixels)");
            Expect(report, "rain-washes-away", washed.changedPixels < splats45.changedPixels / 10,
                washed.changedPixels + " changed pixels after 300 s of rain, " + splats45.changedPixels + " without");
            Capture pool45Dry = results[Key("pool", 45f, "hdr")];
            Expect(report, "rain-spares-sheltered", sheltered.changedPixels > pool45Dry.changedPixels * 0.95f,
                sheltered.changedPixels + " changed pixels under cover after 300 s of rain, " + pool45Dry.changedPixels + " without");
            Expect(report, "wet-surface-rewets", rewet.meanRedness > dried.meanRedness * 1.05f,
                "redness " + dried.meanRedness.ToString("F3", CultureInfo.InvariantCulture) + " dried, "
                + rewet.meanRedness.ToString("F3", CultureInfo.InvariantCulture) + " on a wet surface");

            foreach (ProceduralBloodScene.View view in ProceduralBloodScene.Views)
            {
                Capture capture = results[Key(view.Name, 45f, "hdr")];
                Expect(report, "visible-" + view.Name, capture.changedPixels > 400, capture.changedPixels + " changed pixels at 45 s");
            }
            Capture pool22 = results[Key("pool", 22f, "hdr")], pool45 = results[Key("pool", 45f, "hdr")], pool120 = results[Key("pool", 120f, "hdr")];
            Expect(report, "pool-grows", pool22.changedPixels < pool45.changedPixels && pool45.changedPixels < pool120.changedPixels,
                pool22.changedPixels + " < " + pool45.changedPixels + " < " + pool120.changedPixels + " changed pixels at 22/45/120 s");
            Capture wall2 = results[Key("wall", 8f, "hdr")], wall45 = results[Key("wall", 45f, "hdr")];
            Expect(report, "wall-runs-extend", wall2.changedPixels < wall45.changedPixels, wall2.changedPixels + " < " + wall45.changedPixels + " changed pixels at 8/45 s");
            Capture pool900 = results[Key("pool", 900f, "hdr")];
            Expect(report, "blood-dries-brown", pool900.meanRedness < pool45.meanRedness * 0.85f,
                "redness " + pool45.meanRedness.ToString("F3", CultureInfo.InvariantCulture) + " at 45 s, " + pool900.meanRedness.ToString("F3", CultureInfo.InvariantCulture) + " at 900 s");
            Capture hot = results[Key("pool", 45f, "thermal")], cold = results[Key("pool", 900f, "thermal")];
            Expect(report, "thermal-cools", hot.meanLuminance > cold.meanLuminance * 1.2f,
                "thermal luminance " + hot.meanLuminance.ToString("F3", CultureInfo.InvariantCulture) + " at 45 s, " + cold.meanLuminance.ToString("F3", CultureInfo.InvariantCulture) + " at 900 s");
            Expect(report, "ldr-encoding", ldr.changedPixels > pool45.changedPixels / 2 && ldr.meanLuminance < 0.6f,
                ldr.changedPixels + " changed pixels, mean luminance " + ldr.meanLuminance.ToString("F3", CultureInfo.InvariantCulture));

            report.passed = report.checks.TrueForAll(check => check.passed);
            File.WriteAllText(Path.Combine(output, "verification.json"), JsonUtility.ToJson(report, true));
            if (!report.passed) throw new InvalidOperationException("Procedural blood verification failed: " + JsonUtility.ToJson(report));
            Debug.Log("PASS: procedural blood verification, " + report.checks.Count + " checks, " + report.captures.Count + " captures.");
        }
        finally
        {
            camera.targetTexture = null;
            RenderTexture.active = null;
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(readback);
            ProceduralBloodScene.DestroyExisting();
        }
    }

    private static string Key(string view, float time, string variant)
    {
        return view + "|" + time.ToString(CultureInfo.InvariantCulture) + "|" + variant;
    }

    private static void Expect(Report report, string name, bool passed, string detail)
    {
        report.checks.Add(new Check { name = name, passed = passed, detail = detail });
    }

    private static Color32[] Render(Camera camera, Texture2D readback)
    {
        camera.Render();
        RenderTexture.active = camera.targetTexture;
        readback.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
        readback.Apply();
        RenderTexture.active = null;
        return readback.GetPixels32();
    }

    private static bool[] Covered(Color32[] baseline, Color32[] pixels)
    {
        var covered = new bool[pixels.Length];
        for (int i = 0; i < pixels.Length; i++)
        {
            Color32 a = baseline[i], b = pixels[i];
            covered[i] = Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b) > ChangedThreshold;
        }
        return covered;
    }

    /// <summary>
    /// The in-game writer: drips landing on one spot start a pool, later drips are absorbed
    /// and grow it (no new records), and a wall never pools.
    /// </summary>
    private static void ExpectDripsPool(Report report, Shader shader)
    {
        using (var renderer = new BloodSplatRenderer(shader, 256))
        {
            var writer = new BloodStainWriter(renderer);
            var random = new System.Random(7);
            var spot = new Vector3(10f, 0f, 10f);
            int recordsAtPool = -1;
            float firstRadius = 0f;
            for (int drop = 0; drop < 40; drop++)
            {
                var jitter = new Vector3((float)random.NextDouble() - 0.5f, 0f, (float)random.NextDouble() - 0.5f) * 0.16f;
                writer.AddSplat(spot + jitter, Vector3.up, new Vector3(0f, -3f, 0.5f), 0.05f, 0.8f, (uint)drop + 1u, drop * 0.4f, 0.3f);
                if (recordsAtPool < 0 && PoolRadius(renderer, out firstRadius) > 0) recordsAtPool = renderer.Count;
            }
            for (int drop = 0; drop < 10; drop++)
                writer.AddSplat(new Vector3(0f, 1.2f + drop * 0.01f, 3f), Vector3.back, Vector3.forward, 0.05f, 0.8f, 100u + (uint)drop, 20f, 1f);
            int pools = PoolRadius(renderer, out float finalRadius);
            int splatsAfterPool = renderer.Count - recordsAtPool - 10;
            Expect(report, "drips-merge-into-pool", recordsAtPool > 0 && pools == 1 && splatsAfterPool == 0 && finalRadius > firstRadius * 1.5f,
                "pool after " + recordsAtPool + " records, " + splatsAfterPool + " records added by later floor drips, radius "
                + firstRadius.ToString("F3", CultureInfo.InvariantCulture) + " -> " + finalRadius.ToString("F3", CultureInfo.InvariantCulture)
                + " m, " + pools + " pool(s) after 10 wall drips");
        }
    }

    /// <summary>Number of pool records and the radius of the last one.</summary>
    private static int PoolRadius(BloodSplatRenderer renderer, out float radius)
    {
        int pools = 0;
        radius = 0f;
        for (int index = 0; index < renderer.Count; index++)
        {
            BloodSplat splat = renderer.Get(index);
            if (splat.Kind != BloodSplat.KindPool) continue;
            pools++;
            radius = splat.Radius;
        }
        return pools;
    }

    private static Capture Measure(Color32[] baseline, Color32[] pixels)
    {
        var capture = new Capture();
        double luminance = 0, redness = 0;
        for (int i = 0; i < pixels.Length; i++)
        {
            Color32 a = baseline[i], b = pixels[i];
            if (Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b) <= ChangedThreshold) continue;
            capture.changedPixels++;
            luminance += (0.299 * b.r + 0.587 * b.g + 0.114 * b.b) / 255.0;
            redness += b.r / (double)(b.r + b.g + b.b + 1);
        }
        if (capture.changedPixels > 0)
        {
            capture.meanLuminance = (float)(luminance / capture.changedPixels);
            capture.meanRedness = (float)(redness / capture.changedPixels);
        }
        return capture;
    }

    private static void Save(Texture2D readback, Color32[] pixels, string path)
    {
        readback.SetPixels32(pixels);
        readback.Apply();
        File.WriteAllBytes(path, readback.EncodeToJPG(92));
    }
}
}
#endif
