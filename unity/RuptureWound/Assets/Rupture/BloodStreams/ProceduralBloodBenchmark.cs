#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Rupture.Dismemberment.Classes.BloodStreams;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Rupture.UnityPreview.BloodStreams
{
/// <summary>
/// Rough GPU cost of the procedural blood draw in the fixture scene at 1920x1080: batches of frames
/// are rendered and then synchronised by a one-pixel readback, with and without the blood draw; the
/// difference per frame is the blood's cost. Writes <c>BloodBenchmark/benchmark.json</c>.
/// </summary>
public static class ProceduralBloodBenchmark
{
    private const int Width = 1920;
    private const int Height = 1080;
    private const int WarmupFrames = 30;
    private const int MeasuredFrames = 40;
    // Frames rendered back to back per synchronised sample: keeps the GPU busy (and clocked up)
    // between readbacks instead of idling on every frame.
    private const int FramesPerSample = 8;

    [Serializable]
    private sealed class Result
    {
        public string scenario;
        public int records;
        public float baselineMs;
        public float bloodMs;
        public float costMs;
    }

    [Serializable]
    private sealed class Report
    {
        public string generatedUtc;
        public string graphicsDevice;
        public int width = Width;
        public int height = Height;
        public List<Result> results = new List<Result>();
    }

    [MenuItem("Tools/Rupture/Run Procedural Blood Benchmark")]
    public static void RunBatch()
    {
        string output = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "BloodBenchmark");
        Directory.CreateDirectory(output);
        var report = new Report
        {
            generatedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            graphicsDevice = SystemInfo.graphicsDeviceName + " / " + SystemInfo.graphicsDeviceType
        };
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        GameObject root = ProceduralBloodScene.Build();
        var preview = root.GetComponent<ProceduralBloodPreview>();
        Camera camera = root.GetComponentInChildren<Camera>();
        var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.DefaultHDR);
        target.Create();
        camera.targetTexture = target;
        var probe = new Texture2D(1, 1, TextureFormat.RGBAFloat, false);
        try
        {
            preview.BloodTime = 60f;
            var overview = new ProceduralBloodScene.View("bench", new Vector3(0f, 2.2f, -5.5f), new Vector3(0f, 0f, 0f), 60f);
            ProceduralBloodScene.Frame(camera, overview);
            BloodSplatRenderer renderer = preview.Renderer;

            Measure(report, "typical-2k", camera, preview, probe, () => Fill(renderer, 2000, 4.5f, false));
            Measure(report, "dense-8k", camera, preview, probe, () => Fill(renderer, 8192, 4.5f, false));
            for (int kind = 0; kind <= (int)BloodSplat.KindSmear; kind++)
            {
                int only = kind;
                Measure(report, "only-kind-" + only + "-2k", camera, preview, probe, () => Fill(renderer, 2000, 4.5f, false, only));
            }
            // The in-raid stress test's EFT-sized drops (half sizes 0.225-0.4 m) at about its density.
            Measure(report, "stress-eft-size-300", camera, preview, probe, () => FillStress(renderer, 300, 0.225f, 0.4f));
            Measure(report, "stress-half-size-300", camera, preview, probe, () => FillStress(renderer, 300, 0.1125f, 0.2f));
            Measure(report, "capacity-32k-in-view", camera, preview, probe, () => Fill(renderer, 32768, 4.5f, false));
            Measure(report, "capacity-32k-behind-camera", camera, preview, probe, () => Fill(renderer, 32768, 4.5f, true));
            var close = new ProceduralBloodScene.View("close", new Vector3(0f, 1.1f, -1.0f), new Vector3(0f, 0f, 0f), 60f);
            ProceduralBloodScene.Frame(camera, close);
            Measure(report, "close-overdraw-1k", camera, preview, probe, () => Fill(renderer, 1000, 0.9f, false));

            File.WriteAllText(Path.Combine(output, "benchmark.json"), JsonUtility.ToJson(report, true));
            Debug.Log("PASS: procedural blood benchmark, " + JsonUtility.ToJson(report));
        }
        finally
        {
            camera.targetTexture = null;
            RenderTexture.active = null;
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(probe);
            ProceduralBloodScene.DestroyExisting();
        }
    }

    private static void Measure(Report report, string scenario, Camera camera, ProceduralBloodPreview preview, Texture2D probe, Action fill)
    {
        fill();
        preview.Apply();
        preview.Suppressed = true;
        float baseline = FrameMilliseconds(camera, probe);
        preview.Suppressed = false;
        float blood = FrameMilliseconds(camera, probe);
        report.results.Add(new Result
        {
            scenario = scenario, records = preview.Renderer.Count, baselineMs = baseline, bloodMs = blood, costMs = blood - baseline
        });
    }

    private static float FrameMilliseconds(Camera camera, Texture2D probe)
    {
        for (int i = 0; i < WarmupFrames; i++) RenderSynchronised(camera, probe);
        // Median of the measured frames: the editor occasionally stalls.
        var samples = new float[MeasuredFrames];
        for (int i = 0; i < MeasuredFrames; i++)
        {
            long started = Stopwatch.GetTimestamp();
            for (int frame = 1; frame < FramesPerSample; frame++) camera.Render();
            RenderSynchronised(camera, probe);
            samples[i] = (float)((Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency / FramesPerSample);
        }
        Array.Sort(samples);
        return samples[MeasuredFrames / 2];
    }

    private static void RenderSynchronised(Camera camera, Texture2D probe)
    {
        camera.Render();
        RenderTexture.active = camera.targetTexture;
        probe.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
        RenderTexture.active = null;
    }

    /// <summary>Plain round splats like the in-raid stress test paints, over the floor.</summary>
    private static void FillStress(BloodSplatRenderer renderer, int count, float minimumRadius, float maximumRadius)
    {
        renderer.Clear();
        var random = new System.Random(count);
        float Range(float min, float max) => min + (float)random.NextDouble() * (max - min);
        for (int i = 0; i < count; i++)
        {
            var point = new Vector3(Range(-4.5f, 4.5f), 0f, Range(-2.25f, 2.25f));
            float angle = Range(0f, Mathf.PI * 2f);
            var flow = new Vector3(Mathf.Cos(angle), -4f, Mathf.Sin(angle));
            renderer.Add(ProceduralBloodScene.Splat(point, Vector3.up, flow, Range(minimumRadius, maximumRadius), Range(1f, 1.15f),
                i % 4 == 0 ? 0.9f : 0.6f, Range(0f, 50f), (uint)random.Next()));
        }
    }

    /// <summary>
    /// A realistic mix over the floor within <paramref name="extent"/> of the origin: mostly drops,
    /// some pools, spatter, footprints and smears. <paramref name="behind"/> puts it all behind the
    /// camera (vertex cost only).
    /// </summary>
    private static void Fill(BloodSplatRenderer renderer, int count, float extent, bool behind, int onlyKind = -1)
    {
        renderer.Clear();
        var random = new System.Random(count);
        float Range(float min, float max) => min + (float)random.NextDouble() * (max - min);
        for (int i = 0; i < count; i++)
        {
            var point = new Vector3(Range(-extent, extent), 0f, Range(-extent, extent) * 0.5f);
            if (behind) point.z -= 12f;
            float angle = Range(0f, Mathf.PI * 2f);
            var flow = new Vector3(Mathf.Cos(angle), -0.5f, Mathf.Sin(angle));
            uint seed = (uint)random.Next();
            float spawn = Range(0f, 50f);
            int kind = onlyKind < 0 ? i % 40 : onlyKind == 1 ? 0 : onlyKind == 2 ? 3 : onlyKind == 3 ? 6 : onlyKind == 4 ? 8 : 20;
            BloodSplat record = kind < 2 ? ProceduralBloodScene.Pool(point, Vector3.up, flow, Range(0.2f, 0.7f), spawn, 6f, seed)
                : kind < 5 ? ProceduralBloodScene.Spatter(point, Vector3.up, flow, Range(0.3f, 0.9f), Range(1f, 2.5f), 0.8f, spawn, seed)
                : kind < 8 ? ProceduralBloodScene.Footprint(point, Vector3.up, flow, 0.29f, (i & 1) == 0, Range(0.1f, 1f), 0.1f, spawn, seed)
                : kind < 9 ? ProceduralBloodScene.Smear(point, point + flow * 0.4f, Vector3.up, 0.3f, 0.8f, spawn, seed)
                : ProceduralBloodScene.Splat(point, Vector3.up, flow, Range(0.01f, 0.06f), Range(1f, 2.5f), Range(0.2f, 0.9f), spawn, seed);
            renderer.Add(record);
        }
    }
}
}
#endif
