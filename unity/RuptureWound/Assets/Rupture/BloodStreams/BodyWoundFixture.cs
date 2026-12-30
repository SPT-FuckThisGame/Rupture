#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Rupture.ClothingHarness;
using Rupture.Dismemberment.Classes.BloodStreams;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace Rupture.UnityPreview.BloodStreams
{
/// <summary>
/// Prototype fixture for <c>Rupture/BodyWounds</c> on a real EFT garment: captures next to a reproduction of
/// EFT's texture painter, checks for depth mismatch, sliding under bending joints, hit placement, wound transfer and
/// LOD changes, and measures the GPU cost.
/// Writes everything to <c>BodyWounds/</c> next to the project's Assets folder.
/// </summary>
public static class BodyWoundFixture
{
    private const int Width = 1920;
    private const int Height = 1080;
    private const string GarmentId = "22c9ee24219bae0b";
    private const CameraEvent DrawEvent = CameraEvent.BeforeReflections;
    private const string DebugFill = "WOUND_DEBUG_FILL";
    private const string DebugDamage = "WOUND_DEBUG_DAMAGE";
    private static readonly int NormalsCopyId = Shader.PropertyToID("_NormalsCopy");
    private static readonly int DecalsTexId = Shader.PropertyToID("_DecalsTex");

    [Serializable]
    private sealed class Check
    {
        public string name;
        public bool passed;
        public string detail;
    }

    [Serializable]
    private sealed class Cost
    {
        public string scenario;
        public int wounds;
        public float baselineMs;
        public float withMs;
        public float costMs;
    }

    [Serializable]
    private sealed class Report
    {
        public string generatedUtc;
        public string graphicsDevice;
        public string garment;
        public int vertices;
        public int triangles;
        public long sheetBytes;
        public long bytesPerMesh;
        public long bytesPerRenderer;
        public float addWoundMeanMs;
        public float addWoundWorstMs;
        public float placeMeanMs;
        public float placeWorstMs;
        public float buildMeshMs;
        public bool passed;
        public List<Check> checks = new List<Check>();
        public List<Cost> costs = new List<Cost>();
    }

    /// <summary>One skinned garment with its own skeleton and the LOD0/LOD1 renderers of the fixture file.</summary>
    private sealed class Garment
    {
        internal GameObject Root;
        internal readonly Dictionary<string, Transform> Bones = new Dictionary<string, Transform>();
        internal readonly Dictionary<Transform, Quaternion> RestRotations = new Dictionary<Transform, Quaternion>();
        internal SkinnedMeshRenderer[] Renderers;

        internal Transform Bone(string name) => Bones.First(pair => pair.Key.EndsWith("/" + name, StringComparison.Ordinal)).Value;

        internal void Pose(float amount)
        {
            foreach (KeyValuePair<Transform, Quaternion> rest in RestRotations) rest.Key.localRotation = rest.Value;
            if (amount == 0f) return;
            Turn("Base HumanSpine2", Root.transform.right, 18f * amount);
            Turn("Base HumanSpine3", Vector3.up, 22f * amount);
            Turn("Base HumanRUpperarm", Root.transform.forward, 25f * amount);
            Turn("Base HumanRForearm1", Root.transform.right, -70f * amount);
            Turn("Base HumanLForearm1", Root.transform.right, -45f * amount);
        }

        private void Turn(string bone, Vector3 axis, float degrees)
        {
            Transform transform = Bone(bone);
            transform.rotation = Quaternion.AngleAxis(degrees, axis) * transform.rotation;
        }
    }

    private readonly struct Shot
    {
        internal readonly Vector3 Origin;
        internal readonly Vector3 Direction;
        internal readonly BodyWoundKind Kind;
        internal readonly float Volume;
        internal readonly float Time;
        internal readonly uint Seed;

        internal Shot(Vector3 origin, Vector3 direction, BodyWoundKind kind, float volume, float time, uint seed)
        {
            Origin = origin;
            Direction = direction.normalized;
            Kind = kind;
            Volume = volume;
            Time = time;
            Seed = seed;
        }
    }

    private struct Hit
    {
        internal int Triangle;
        internal Vector3 Barycentric;
        internal Vector3 World;
    }

    private static readonly List<BodyWoundSurface> Drawn = new List<BodyWoundSurface>();
    private static Material _woundMaterial;
    private static Material _paintMaterial;
    private static RenderTexture _sheet;
    private static Camera _camera;
    private static CommandBuffer _commands;

    [MenuItem("Tools/Rupture/Run Body Wound Prototype")]
    public static void RunBatch()
    {
        string project = Directory.GetParent(Application.dataPath).FullName;
        string output = Path.Combine(project, "BodyWounds");
        Directory.CreateDirectory(output);
        foreach (string stale in Directory.GetFiles(output)) File.Delete(stale);
        string fixtures = Environment.GetEnvironmentVariable("RPT_WOUND_FIXTURES");
        string input = Environment.GetEnvironmentVariable("RPT_WOUND_INPUT");

        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        GameObject room = ProceduralBloodScene.Build();
        room.GetComponent<ProceduralBloodPreview>().Suppressed = true;
        _camera = room.GetComponentInChildren<Camera>();
        Shader woundShader = Require(BodyWoundSurface.ShaderName);
        _sheet = BodyWoundSheet.Create(Require(BodyWoundSheet.ShaderName));
        Shader.SetGlobalTexture(BodyWoundSheet.SheetId, _sheet);
        _woundMaterial = new Material(woundShader);
        _woundMaterial.EnableKeyword("LIGHTPROBE_SH");
        _paintMaterial = new Material(Require("Hidden/Rupture/EftPaintFixture"));
        _paintMaterial.SetTexture("_Decal", LoadTexture(Path.Combine(input, "blood1.png"), false));

        var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
        target.Create();
        _camera.targetTexture = target;
        var readback = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
        var catalog = JsonConvert.DeserializeObject<ClothingCatalog>(File.ReadAllText(Path.Combine(fixtures, "catalog.json")));
        GarmentEntry entry = catalog.Garments.Single(garment => garment.Id == GarmentId);
        GarmentFixture fixture = FixtureIO.Read(fixtures, entry);
        Mesh[] meshes = fixture.Renderers.Select(renderer => renderer.Mesh.Create()).ToArray();
        Material cloth = CreateCloth(input);
        Garment garment = CreateGarment(fixture, meshes, cloth, new Vector3(0f, 0f, -1f));
        SetTime(30f);

        SavePng(_sheet, Path.Combine(output, "sheet.png"));
        BodyWoundMesh[] restMeshes = meshes.Select(mesh => new BodyWoundMesh(mesh)).ToArray();
        var report = new Report
        {
            generatedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            graphicsDevice = SystemInfo.graphicsDeviceName + " / " + SystemInfo.graphicsDeviceType,
            garment = entry.Bundle, vertices = meshes[0].vertexCount, triangles = restMeshes[0].Triangles.Length / 3,
            sheetBytes = (long)BodyWoundSheet.Resolution * BodyWoundSheet.Resolution * 4 * 4 / 3, bytesPerMesh = meshes[0].vertexCount * 16L
        };
        try
        {
            BodyWoundSurface surface = Track(new BodyWoundSurface(garment.Renderers[0], restMeshes[0], BodyWoundSurfaceKind.Fabric));
            report.bytesPerRenderer = surface.GpuBytes;
            Bounds bounds = garment.Renderers[0].bounds;
            Vector3 chest = bounds.center + new Vector3(0f, 0.08f, 0f);
            Render(readback);

            CheckDepth(report, garment, surface, readback, chest);
            CheckSliding(report, garment, surface, restMeshes[0], readback, chest);
            CheckPlacement(report, garment, meshes[0], restMeshes[0], chest);
            CheckRing(report, restMeshes[0]);
            CheckTransfer(report, meshes[0], restMeshes[0]);
            CheckReadback(report, meshes[0], restMeshes[0]);
            CheckCameras(report, garment, restMeshes, readback, chest, output);
            CaptureKinds(garment, surface, restMeshes[0], readback, chest, output);
            CaptureStopped(garment, surface, restMeshes[0], readback, chest, output);
            CaptureExits(garment, surface, restMeshes[0], readback, chest, output);
            CaptureComparison(garment, surface, restMeshes, readback, chest, output);
            Benchmark(report, garment, surface, restMeshes, fixture, meshes, cloth, chest);
            report.passed = report.checks.All(check => check.passed);
            File.WriteAllText(Path.Combine(output, "report.json"), JsonUtility.ToJson(report, true));
            Debug.Log("Body wound prototype: " + JsonUtility.ToJson(report));
        }
        finally
        {
            foreach (BodyWoundSurface surface in Drawn) surface.Dispose();
            Drawn.Clear();
            foreach (BodyWoundMesh mesh in restMeshes) mesh.Dispose();
            _camera.targetTexture = null;
            RenderTexture.active = null;
            target.Release();
            _sheet.Release();
        }
    }

    #region Checks

    /// <summary>
    /// Every visible garment pixel must accept the second draw. A pixel that fails the depth test here would
    /// flicker in game. Runs in several poses and distances.
    /// </summary>
    private static void CheckDepth(Report report, Garment garment, BodyWoundSurface surface, Texture2D readback, Vector3 chest)
    {
        surface.Clear();
        foreach (Vector3 axis in new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back })
            surface.Add(new BodyWound { Center = new Vector3(0f, 0f, 1.2f), Size = 6f, Axis = axis, Tangent = Vector3.Cross(axis, new Vector3(axis.y, axis.z, axis.x)), Stretch = 1f });
        Material original = garment.Renderers[0].sharedMaterial;
        var flat = new Material(Require("Unlit/Color")) { color = Color.magenta };
        int visible = 0, missing = 0;
        foreach (float pose in new[] { 0f, 0.35f, 1f })
        foreach (float distance in new[] { 0.45f, 1.6f, 6f, 25f })
        {
            garment.Pose(pose);
            Look(chest + new Vector3(0.3f, 0.1f, -1f).normalized * distance, chest, 60f);
            // The mask comes from the ordinary deferred draw of the same mesh with the wound pass off.
            SetDrawn();
            garment.Renderers[0].enabled = false;
            Color32[] empty = Render(readback);
            garment.Renderers[0].enabled = true;
            Color32[] with = Render(readback);
            SetDrawn(surface);
            _woundMaterial.EnableKeyword(DebugFill);
            Color32[] filled = Render(readback);
            _woundMaterial.DisableKeyword(DebugFill);
            for (int i = 0; i < with.Length; i++)
            {
                if (Difference(empty[i], with[i]) < 24) continue;
                visible++;
                if (!IsMarker(filled[i])) missing++;
            }
        }
        garment.Renderers[0].sharedMaterial = original;
        UnityEngine.Object.DestroyImmediate(flat);
        garment.Pose(0f);
        surface.Clear();
        Expect(report, "depth-match", visible > 100000 && missing == 0,
            missing + " of " + visible + " garment pixels rejected the wound draw over 12 pose/distance views");
    }

    /// <summary>The drawn hole must stay on the skinned surface point that was hit while the joints bend.</summary>
    private static void CheckSliding(Report report, Garment garment, BodyWoundSurface surface, BodyWoundMesh rest, Texture2D readback, Vector3 chest)
    {
        SkinnedMeshRenderer renderer = garment.Renderers[0];
        var random = new System.Random(7);
        float worst = 0f, total = 0f;
        int measured = 0, covered = 0;
        string folder = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "BodyWounds");
        SetDrawn(surface);
        for (int attempt = 0; attempt < 60 && measured < 40; attempt++)
        {
            garment.Pose(0f);
            Vector3 aim = chest + new Vector3(Range(random, -0.38f, 0.38f), Range(random, -0.3f, 0.2f), 0f);
            var shot = new Shot(aim + new Vector3(0f, 0f, -2f), Vector3.forward, BodyWoundKind.Entry, 0.5f, 0f, (uint)attempt + 1u);
            if (!Raycast(renderer, rest, shot, false, out Hit hit)) continue;
            surface.Clear();
            BodyWound wound = ToRest(renderer, rest, shot, hit);
            wound.RunLength = 0f;
            surface.Add(wound);
            garment.Pose(1f);
            Vector3 expected = SkinnedPoint(renderer, rest, hit);
            Vector3 normal = SkinnedNormal(renderer, rest, hit);
            Look(expected + normal * 0.5f, expected, 40f);
            // Something else bent in front of the hole (a collar, an arm): its visible part says nothing about sliding.
            if (IsCovered(renderer, rest, expected, normal))
            {
                covered++;
                continue;
            }
            _woundMaterial.EnableKeyword(DebugDamage);
            Color32[] pixels = Render(readback);
            _woundMaterial.DisableKeyword(DebugDamage);
            double x = 0, y = 0;
            int count = 0;
            for (int i = 0; i < pixels.Length; i++)
            {
                if (!IsMarker(pixels[i])) continue;
                x += i % Width;
                y += i / Width;
                count++;
            }
            if (count < 40) continue;
            var centroid = new Vector2((float)(x / count), (float)(y / count));
            float metresPerPixel = 2f * 0.5f * Mathf.Tan(20f * Mathf.Deg2Rad) / Height;
            float error = Vector2.Distance(centroid, new Vector2(Width * 0.5f, Height * 0.5f)) * metresPerPixel * 1000f;
            if (error > 5f)
            {
                Debug.Log(string.Format(CultureInfo.InvariantCulture, "Sliding outlier {0}: {1:F1} mm, {2} marker pixels, rest {3}, axis {4}",
                    attempt, error, count, wound.Center.ToString("F3"), wound.Axis.ToString("F2")));
                Save(pixels, readback, Path.Combine(folder, "outlier-" + attempt + ".jpg"));
                Save(Render(readback), readback, Path.Combine(folder, "outlier-" + attempt + "-lit.jpg"));
            }
            worst = Mathf.Max(worst, error);
            total += error;
            measured++;
        }
        garment.Pose(0f);
        surface.Clear();
        Expect(report, "no-sliding", measured >= 25 && worst < 5f, string.Format(CultureInfo.InvariantCulture,
            "{0} holes after bending spine, shoulder and elbows: mean offset {1:F2} mm, worst {2:F2} mm from the hit surface point (hole radius 4-8 mm); {3} covered holes skipped",
            measured, total / Mathf.Max(measured, 1), worst, covered));
    }

    /// <summary>
    /// The runtime places hits on a worker from bone poses alone. It must find the surface point that a ray through the
    /// posed mesh finds, in a bent pose, with the collider hit up to 4 cm off the surface and the hit bone unknown.
    /// </summary>
    private static void CheckPlacement(Report report, Garment garment, Mesh mesh, BodyWoundMesh rest, Vector3 chest)
    {
        SkinnedMeshRenderer renderer = garment.Renderers[0];
        garment.Pose(1f);
        Transform[] bones = renderer.bones;
        var pose = new Matrix4x4[bones.Length];
        for (int i = 0; i < pose.Length; i++) pose[i] = bones[i].localToWorldMatrix;
        var random = new System.Random(23);
        var shots = new List<(BodyWoundHit Hit, Vector3 Expected)>();
        for (int attempt = 0; attempt < 400 && shots.Count < 120; attempt++)
        {
            bool exit = attempt % 3 == 0;
            Vector3 aim = chest + new Vector3(Range(random, -0.3f, 0.3f), Range(random, -0.3f, 0.2f), 0f);
            var shot = new Shot(aim + new Vector3(Range(random, -1f, 1f), Range(random, -0.3f, 0.3f), -2f), Vector3.forward, BodyWoundKind.Entry, 0.5f, 0f, (uint)attempt + 1u);
            shot = new Shot(shot.Origin, aim - shot.Origin, shot.Kind, shot.Volume, shot.Time, shot.Seed);
            if (!Raycast(renderer, rest, shot, false, out Hit entry)) continue;
            Hit expected = entry;
            // The runtime looks for an exit within a body's thickness; longer paths cross an arm and the chest.
            if (exit && (!Raycast(renderer, rest, shot, true, out expected) || Vector3.Distance(expected.World, entry.World) > 0.4f ||
                Vector3.Distance(expected.World, entry.World) < 0.08f)) continue;
            float depth = exit ? 0f : Range(random, -0.04f, 0.04f);
            shots.Add((new BodyWoundHit
            {
                Kind = exit ? BodyWoundKind.Exit : BodyWoundKind.Entry, Point = entry.World + shot.Direction * depth, Direction = shot.Direction, Volume = 0.5f, Seed = shot.Seed
            }, Interpolate(rest.Positions, rest, expected)));
        }
        var errors = new List<float>();
        var exitErrors = new List<float>();
        var times = new List<double>();
        int missed = 0;
        string failure = null;
        var worker = new System.Threading.Thread(() =>
        {
            try
            {
                var triangles = new List<int>();
                foreach (var shot in shots)
                {
                    long started = Stopwatch.GetTimestamp();
                    bool placed = BodyWoundProjection.TryPlace(rest, pose, -1, shot.Hit, out BodyWound wound, out _);
                    if (placed) BodyWoundSurface.FindTriangles(rest, wound, triangles);
                    times.Add((Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency);
                    if (placed) (shot.Hit.Kind == BodyWoundKind.Exit ? exitErrors : errors).Add(Vector3.Distance(wound.Center, shot.Expected) * 1000f);
                    else missed++;
                }
            }
            catch (Exception exception)
            {
                failure = exception.ToString();
            }
        });
        worker.Start();
        worker.Join();
        garment.Pose(0f);
        errors.Sort();
        report.placeMeanMs = (float)times.Average();
        report.placeWorstMs = (float)times.Max();
        long buildStarted = Stopwatch.GetTimestamp();
        for (int i = 0; i < 8; i++) new BodyWoundMesh(mesh).Dispose();
        report.buildMeshMs = (float)((Stopwatch.GetTimestamp() - buildStarted) * 1000.0 / Stopwatch.Frequency / 8);
        exitErrors.Sort();
        Expect(report, "placement", failure == null && errors.Count >= 60 && exitErrors.Count >= 20 && missed <= shots.Count / 20 &&
            errors[errors.Count / 2] < 2f && errors[(int)(errors.Count * 0.9f)] < 15f && exitErrors[exitErrors.Count / 2] < 5f,
            failure ?? "bent pose, worker thread, distance to the exact surface point: hits " + Spread(errors) + "; exits " + Spread(exitErrors) + "; " + missed + " missed");
    }

    private static string Spread(List<float> sorted) => sorted.Count == 0 ? "none" : string.Format(CultureInfo.InvariantCulture,
        "({0}) median {1:F2} mm, 90 % {2:F1} mm, worst {3:F1} mm", sorted.Count, sorted[sorted.Count / 2], sorted[(int)(sorted.Count * 0.9f)], sorted[sorted.Count - 1]);

    /// <summary>Past 255 wounds the oldest leaves every triangle; what stays must match a fresh index of the last 255.</summary>
    private static void CheckRing(Report report, BodyWoundMesh rest)
    {
        var random = new System.Random(11);
        var wounds = new List<BodyWound>();
        for (int i = 0; i < 330; i++)
        {
            int vertex = random.Next(rest.Positions.Length);
            wounds.Add(BodyWound.Create((BodyWoundKind)(i % 6), rest.Positions[vertex], -rest.Normals[vertex], rest.Normals[vertex], Vector3.back, 0.6f, i, (uint)i));
        }
        var ring = new BodyWoundSurface(null, rest, BodyWoundSurfaceKind.Fabric);
        foreach (BodyWound wound in wounds) ring.Add(wound);
        var triangles = new List<int>();
        int misplaced = 0, holes = 0, lost = 0;
        var allowed = new HashSet<int>[BodyWoundSurface.MaximumWounds];
        for (int i = 0; i < allowed.Length; i++)
        {
            BodyWoundSurface.FindTriangles(rest, ring[i], triangles);
            allowed[i] = new HashSet<int>(triangles);
        }
        byte[] slots = ring.Slots;
        for (int triangle = 0; triangle < slots.Length / BodyWoundSurface.WoundsPerTriangle; triangle++)
        {
            bool ended = false;
            int listed = 0;
            for (int slot = 0; slot < BodyWoundSurface.WoundsPerTriangle; slot++)
            {
                int id = slots[triangle * BodyWoundSurface.WoundsPerTriangle + slot];
                if (id == 0) { ended = true; continue; }
                if (ended) holes++;
                if (!allowed[id - 1].Contains(triangle)) misplaced++;
                listed++;
            }
            if (listed == 0 && allowed.Any(set => set.Contains(triangle))) lost++;
        }
        float oldest = Enumerable.Range(0, ring.Count).Min(i => ring[i].SpawnTime);
        ring.Dispose();
        // A triangle that was full may have dropped a wound before room was made, so only an emptied one counts as lost.
        Expect(report, "ring", ring.Count == 255 && misplaced == 0 && holes == 0 && lost == 0 && oldest > 60f, string.Format(CultureInfo.InvariantCulture,
            "330 wounds added, {0} kept, oldest is number {1:F0}; {2} stale references, {3} gaps, {4} triangles that lost all their wounds", ring.Count, oldest, misplaced, holes, lost));
    }

    /// <summary>An opened head uses its own rest space: wounds moved into it must land on the same triangles.</summary>
    private static void CheckTransfer(Report report, Mesh mesh, BodyWoundMesh rest)
    {
        Matrix4x4 move = Matrix4x4.TRS(new Vector3(0.4f, -1.1f, 0.3f), Quaternion.Euler(35f, 80f, -20f), Vector3.one);
        Mesh moved = UnityEngine.Object.Instantiate(mesh);
        moved.vertices = mesh.vertices.Select(move.MultiplyPoint3x4).ToArray();
        moved.normals = mesh.normals.Select(move.MultiplyVector).ToArray();
        moved.bindposes = mesh.bindposes.Select(bindpose => bindpose * move.inverse).ToArray();
        var target = new BodyWoundMesh(moved);
        var random = new System.Random(5);
        var before = new List<int>();
        var after = new List<int>();
        int expected = 0, same = 0;
        for (int i = 0; i < 40; i++)
        {
            int vertex = random.Next(rest.Positions.Length), bone = rest.DominantBone(vertex);
            BodyWound wound = BodyWound.Create((BodyWoundKind)(i % 6), rest.Positions[vertex], -rest.Normals[vertex], rest.Normals[vertex], Vector3.back, 0.6f, 0f, (uint)i);
            BodyWoundSurface.FindTriangles(rest, wound, before);
            BodyWoundSurface.FindTriangles(target, wound.Transformed(target.Bindposes[bone].inverse * rest.Bindposes[bone]), after);
            // The box around a wound is axis-aligned, so the rotated index may list a few more far triangles.
            var near = new HashSet<int>(after);
            float bound = wound.Bound;
            foreach (int triangle in before)
            {
                Vector3 a = rest.Positions[rest.Triangles[triangle * 3]];
                if ((a - wound.Center).sqrMagnitude > bound * bound) continue;
                expected++;
                if (near.Contains(triangle)) same++;
            }
        }
        UnityEngine.Object.DestroyImmediate(moved);
        Expect(report, "transfer", expected > 1000 && same == expected, same + " of " + expected + " wounded triangles found again after moving the wounds into another rest space");
    }

    /// <summary>A mesh whose geometry only the GPU has must give the same rest pose as a readable one.</summary>
    private static void CheckReadback(Report report, Mesh mesh, BodyWoundMesh rest)
    {
        Mesh hidden = UnityEngine.Object.Instantiate(mesh);
        hidden.UploadMeshData(true);
        var copy = new BodyWoundMesh(ReadSource(hidden), hidden.bindposes);
        float position = 0f, normal = 0f, weight = 0f;
        for (int i = 0; i < rest.Positions.Length; i++)
        {
            position = Mathf.Max(position, (rest.Positions[i] - copy.Positions[i]).magnitude);
            normal = Mathf.Max(normal, (rest.Normals[i].normalized - copy.Normals[i]).magnitude);
        }
        bool sameWeights = rest.FirstWeight.SequenceEqual(copy.FirstWeight) && rest.Weights.Length == copy.Weights.Length;
        for (int i = 0; sameWeights && i < rest.Weights.Length; i++)
        {
            weight = Mathf.Max(weight, Mathf.Abs(rest.Weights[i].weight - copy.Weights[i].weight));
            sameWeights = rest.Weights[i].boneIndex == copy.Weights[i].boneIndex;
        }
        Expect(report, "readback", !hidden.isReadable && position == 0f && normal < 1e-5f && weight < 1e-5f && sameWeights &&
            rest.Triangles.SequenceEqual(copy.Triangles) && rest.SubmeshTriangleBase.SequenceEqual(copy.SubmeshTriangleBase) && rest.Bindposes.SequenceEqual(copy.Bindposes),
            string.Format(CultureInfo.InvariantCulture, "unreadable copy: position error {0}, normal error {1}, weight error {2}, same bones {3}", position, normal, weight, sameWeights));
        UnityEngine.Object.DestroyImmediate(hidden);
    }

    /// <summary>The same data the plugin reads from a bundle, taken from the GPU instead.</summary>
    private static BodyWoundMeshSource ReadSource(Mesh mesh)
    {
        BodyWoundMeshSource.Channel Channel(VertexAttribute attribute) => mesh.HasVertexAttribute(attribute) ? new BodyWoundMeshSource.Channel
        {
            Stream = mesh.GetVertexAttributeStream(attribute), Offset = mesh.GetVertexAttributeOffset(attribute),
            Dimension = mesh.GetVertexAttributeDimension(attribute), Format = (int)mesh.GetVertexAttributeFormat(attribute)
        } : default;
        byte[][] streams = Enumerable.Range(0, mesh.vertexBufferCount).Select(stream => ReadBuffer(mesh.GetVertexBuffer(stream), out _)).ToArray();
        var source = new BodyWoundMeshSource
        {
            VertexCount = mesh.vertexCount, Vertices = streams.SelectMany(stream => stream).ToArray(),
            StreamStart = streams.Select((stream, index) => streams.Take(index).Sum(before => before.Length)).ToArray(),
            StreamStride = streams.Select((stream, index) => mesh.GetVertexBufferStride(index)).ToArray(),
            Submeshes = Enumerable.Range(0, mesh.subMeshCount).Select(index => new BodyWoundMeshSource.Submesh
                { Start = (int)mesh.GetIndexStart(index), Count = (int)mesh.GetIndexCount(index), BaseVertex = (int)mesh.GetBaseVertex(index) }).ToArray(),
            Position = Channel(VertexAttribute.Position), Normal = Channel(VertexAttribute.Normal),
            Weight = Channel(VertexAttribute.BlendWeight), Bone = Channel(VertexAttribute.BlendIndices)
        };
        source.Indices = ReadBuffer(mesh.GetIndexBuffer(), out source.IndexStride);
        return source;
    }

    private static byte[] ReadBuffer(GraphicsBuffer buffer, out int stride)
    {
        using (buffer)
        {
            stride = buffer.stride;
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(buffer);
            request.WaitForCompletion();
            if (request.hasError) throw new InvalidOperationException("The GPU readback failed.");
            return request.GetData<byte>().ToArray();
        }
    }

    /// <summary>
    /// Both LODs carry the wounds. Whichever Unity picks for a frame must show them in that same frame, a hidden or
    /// shadow-only renderer must not draw, and a still scene must not record again.
    /// </summary>
    private static void CheckCameras(Report report, Garment garment, BodyWoundMesh[] rest, Texture2D readback, Vector3 chest, string output)
    {
        SkinnedMeshRenderer high = garment.Renderers[0], low = garment.Renderers[1];
        BodyWoundSurface[] surfaces = { Track(new BodyWoundSurface(high, rest[0], BodyWoundSurfaceKind.Fabric)), Track(new BodyWoundSurface(low, rest[1], BodyWoundSurfaceKind.Fabric)) };
        foreach (Shot shot in MixedShots(chest, 14, 3, 0.2f))
        {
            Apply(high, rest[0], shot, surfaces[0]);
            CopyWounds(high, rest[0], shot, surfaces[1]);
        }
        high.enabled = low.enabled = true;
        float lodBias = QualitySettings.lodBias;
        QualitySettings.lodBias = 1f;
        LODGroup lods = garment.Root.AddComponent<LODGroup>();
        lods.SetLODs(new[] { new LOD(0.4f, new Renderer[] { high }), new LOD(0.001f, new Renderer[] { low }) });
        lods.RecalculateBounds();
        var views = new[] { chest + new Vector3(0.1f, 0f, -0.8f), chest + new Vector3(0.3f, 0f, -9f), chest + new Vector3(-0.1f, 0f, -0.8f), chest + new Vector3(-0.3f, 0f, -9f) };
        var differences = new int[views.Length];
        var painted = new int[views.Length];
        int still, recorded, shadowOnly;
        using (var cameras = new BodyWoundCameras(_woundMaterial, DrawEvent, camera => camera == _camera))
        {
            foreach (BodyWoundSurface surface in surfaces) cameras.Add(surface);
            SetDrawn();
            var actual = new Color32[views.Length][];
            for (int i = 0; i < views.Length; i++)
            {
                Look(views[i], chest, i % 2 == 0 ? 50f : 35f);
                // One frame per view: the first after the LOD change is the one that would flicker.
                actual[i] = Render(readback);
                Save(actual[i], readback, Path.Combine(output, "lod-switch-" + i + ".jpg"));
            }
            int before = cameras.Recordings;
            for (int i = 0; i < 5; i++) Render(readback);
            still = cameras.Recordings - before;
            recorded = before;
            high.shadowCastingMode = low.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            Color32[] hidden = Render(readback);
            foreach (BodyWoundSurface surface in surfaces) cameras.Remove(surface);
            Color32[] hiddenReference = Render(readback);
            shadowOnly = CountDifferent(hidden, hiddenReference);
            high.shadowCastingMode = low.shadowCastingMode = ShadowCastingMode.On;
            UnityEngine.Object.DestroyImmediate(lods);
            for (int i = 0; i < views.Length; i++)
            {
                high.enabled = i % 2 == 0;
                low.enabled = i % 2 == 1;
                Look(views[i], chest, i % 2 == 0 ? 50f : 35f);
                SetDrawn();
                Color32[] clean = Render(readback);
                SetDrawn(surfaces[i % 2]);
                Color32[] reference = Render(readback);
                differences[i] = CountDifferent(actual[i], reference);
                painted[i] = CountDifferent(clean, reference);
            }
        }
        SetDrawn();
        QualitySettings.lodBias = lodBias;
        high.enabled = true;
        low.enabled = false;
        Expect(report, "cameras", differences.All(count => count == 0) && painted.All(count => count > 500) && still == 0 && shadowOnly == 0, string.Format(CultureInfo.InvariantCulture,
            "pixels that differ from the right LOD's wounds in the first frame after a change: {0} (of {1} wounded pixels); {2} recordings for 4 views, {3} for 5 still frames; {4} pixels drawn for a shadow-only body",
            string.Join("/", differences), string.Join("/", painted), recorded, still, shadowOnly));
    }

    private static int CountDifferent(Color32[] left, Color32[] right)
    {
        int count = 0;
        for (int i = 0; i < left.Length; i++)
            if (Difference(left[i], right[i]) > 6) count++;
        return count;
    }

    /// <summary>Whether other geometry hides the point, or a 10 mm ring around it, from half a metre along its normal.</summary>
    private static bool IsCovered(SkinnedMeshRenderer renderer, BodyWoundMesh rest, Vector3 point, Vector3 normal)
    {
        Vector3 side = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
        Vector3 eye = point + normal * 0.5f;
        for (int i = 0; i < 9; i++)
        {
            Vector3 target = i == 8 ? point : point + Quaternion.AngleAxis(i * 45f, normal) * side * 0.01f;
            var ray = new Shot(eye, target - eye, BodyWoundKind.Entry, 0f, 0f, 0u);
            if (Raycast(renderer, rest, ray, false, out Hit hit) && Vector3.Dot(hit.World - point, normal) > 0.012f) return true;
        }
        return false;
    }

    #endregion

    #region Captures

    private static void CaptureKinds(Garment garment, BodyWoundSurface surface, BodyWoundMesh rest, Texture2D readback, Vector3 chest, string output)
    {
        SkinnedMeshRenderer renderer = garment.Renderers[0];
        SetDrawn(surface);
        foreach (BodyWoundSurfaceKind material in new[] { BodyWoundSurfaceKind.Fabric, BodyWoundSurfaceKind.Skin, BodyWoundSurfaceKind.Armor })
        {
            surface.Clear();
            surface.Kind = material;
            SetDrawn(surface);
            for (int kind = 0; kind < 5; kind++)
            {
                // Exits are drawn on the side the bullet leaves, so those shots come from behind.
                bool exit = kind == (int)BodyWoundKind.Exit;
                Vector3 aim = chest + new Vector3(-0.14f + 0.14f * (kind % 3), kind < 3 ? 0.04f : -0.14f, 0f);
                var shot = new Shot(aim + new Vector3(0f, 0f, exit ? 2f : -2f), exit ? Vector3.back : Vector3.forward, (BodyWoundKind)kind, 0.75f, 0f, 40u + (uint)kind);
                if (Raycast(renderer, rest, shot, exit, out Hit hit)) surface.Add(ToRest(renderer, rest, shot, hit));
            }
            Look(chest + new Vector3(0.05f, -0.03f, -0.85f), chest + new Vector3(0f, -0.04f, 0f), 36f);
            foreach (float time in material == BodyWoundSurfaceKind.Fabric ? new[] { 0.1f, 2f, 30f, 600f } : new[] { 30f })
            {
                SetTime(time);
                Save(Render(readback), readback, Path.Combine(output, "kinds-" + material + "-t" + time.ToString("000.#", CultureInfo.InvariantCulture) + ".jpg"));
            }
        }
        surface.Kind = BodyWoundSurfaceKind.Fabric;
        surface.Clear();
        SetTime(30f);
    }

    /// <summary>Rounds that hit gear, four stopped and two through, on both gear materials, next to HollywoodFX's stamps.</summary>
    private static void CaptureStopped(Garment garment, BodyWoundSurface surface, BodyWoundMesh rest, Texture2D readback, Vector3 chest, string output)
    {
        foreach (BodyWoundSurfaceKind material in new[] { BodyWoundSurfaceKind.Fabric, BodyWoundSurfaceKind.Armor })
        {
            surface.Clear();
            surface.Kind = material;
            SetDrawn(surface);
            var shots = new List<Shot>();
            for (int i = 0; i < 6; i++)
            {
                Vector3 aim = chest + new Vector3(-0.12f + 0.12f * (i % 3) + 0.03f, i < 3 ? 0f : -0.12f, 0f);
                var shot = new Shot(aim + new Vector3(0.3f, 0.1f, -2f), new Vector3(-0.15f, -0.05f, 1f), i < 4 ? BodyWoundKind.Absorbed : BodyWoundKind.ThroughArmor, 0.3f, 0f, 700u + (uint)i);
                shots.Add(shot);
                if (Raycast(garment.Renderers[0], rest, shot, false, out Hit hit)) surface.Add(ToRest(garment.Renderers[0], rest, shot, hit));
            }
            CaptureStoppedViews(readback, chest, Path.Combine(output, "stopped-" + material));
            // HollywoodFX's stamp for the same material: Metal for armour, Fabric for packs and rigs.
            string stamp = Path.Combine(Environment.GetEnvironmentVariable("RPT_WOUND_INPUT"), "hfx/Hole_" + (material == BodyWoundSurfaceKind.Armor ? "Metal" : "Vest") + ".png");
            if (!File.Exists(stamp)) continue;
            _paintMaterial.SetTexture("_Decal", LoadTexture(stamp, false));
            RenderTexture painted = PaintLikeEft(garment.Renderers[0], rest, shots, 1024, 0.1f, 0.115f);
            SetDrawn();
            garment.Renderers[0].sharedMaterial.SetTexture(DecalsTexId, painted);
            CaptureStoppedViews(readback, chest, Path.Combine(output, "stopped-" + material + "-hfx"));
            garment.Renderers[0].sharedMaterial.SetTexture(DecalsTexId, Texture2D.blackTexture);
            painted.Release();
        }
        surface.Kind = BodyWoundSurfaceKind.Fabric;
        surface.Clear();
    }

    private static void CaptureStoppedViews(Texture2D readback, Vector3 chest, string path)
    {
        Look(chest + new Vector3(0f, -0.06f, -0.55f), chest + new Vector3(0f, -0.06f, 0f), 42f);
        Save(Render(readback), readback, path + "-near.jpg");
        Look(chest + new Vector3(0.12f, 0.06f, -0.3f), chest + new Vector3(-0.03f, -0.02f, 0f), 34f);
        Save(Render(readback), readback, path + "-close.jpg");
        Look(chest + new Vector3(0.3f, 0f, -3f), chest, 30f);
        Save(Render(readback), readback, path + "-far.jpg");
    }

    /// <summary>Close-ups of eight exits with different seeds on the back, alone on the cloth, fresh and after half a minute.</summary>
    private static void CaptureExits(Garment garment, BodyWoundSurface surface, BodyWoundMesh rest, Texture2D readback, Vector3 chest, string output)
    {
        SetDrawn(surface);
        for (int page = 0; page < 2; page++)
        {
            surface.Clear();
            for (int i = 0; i < 4; i++)
            {
                Vector3 aim = chest + new Vector3(i % 2 == 0 ? -0.09f : 0.09f, i < 2 ? 0.02f : -0.14f, 0f);
                var shot = new Shot(aim + new Vector3(0.2f, 0.1f, -2f), new Vector3(-0.1f, -0.05f, 1f), BodyWoundKind.Exit, 0.45f + 0.15f * i, 0f, 900u + (uint)(page * 4 + i));
                if (Raycast(garment.Renderers[0], rest, shot, true, out Hit hit)) surface.Add(ToRest(garment.Renderers[0], rest, shot, hit));
            }
            Look(chest + new Vector3(0f, -0.06f, 0.62f), chest + new Vector3(0f, -0.06f, 0f), 42f);
            foreach (float time in new[] { 0.5f, 30f })
            {
                SetTime(time);
                Save(Render(readback), readback, Path.Combine(output, "exits-" + page + "-t" + time.ToString("00.#", CultureInfo.InvariantCulture) + ".jpg"));
            }
            // From the side, where the surface turns away from the shots.
            Look(chest + new Vector3(-0.6f, -0.02f, 0.25f), chest + new Vector3(-0.08f, -0.08f, 0f), 42f);
            Save(Render(readback), readback, Path.Combine(output, "exits-" + page + "-side.jpg"));
        }
        surface.Clear();
        SetTime(30f);
    }

    /// <summary>The same shots with EFT's painter, with HollywoodFX's settings for it and with the wound shader, on LOD0 and LOD1.</summary>
    private static void CaptureComparison(Garment garment, BodyWoundSurface surface, BodyWoundMesh[] rest, Texture2D readback, Vector3 chest, string output)
    {
        List<Shot> shots = MixedShots(chest, 14, 3, 0.2f);
        var views = new (string Name, Vector3 Position, Vector3 Target, float Fov)[]
        {
            ("near", chest + new Vector3(0.12f, 0f, -0.75f), chest + new Vector3(0f, -0.05f, 0f), 45f),
            ("far", chest + new Vector3(0.8f, 0.1f, -2.6f), chest, 35f),
            ("back", chest + new Vector3(-0.2f, 0.05f, 0.95f), chest + new Vector3(0f, -0.05f, 0f), 45f)
        };
        string input = Environment.GetEnvironmentVariable("RPT_WOUND_INPUT");
        // HollywoodFX paints through the same painter: its own stamp, 10-11.5 cm half size, 1024 (512 with Rupture's cap).
        foreach (var painter in new (string Name, string Stamp, int Resolution, float Smallest, float Largest)[]
        {
            ("eft256", "blood1.png", 256, 0.05f, 0.06f),
            ("hfx1024", "hfx/Blood_Body_1.png", 1024, 0.1f, 0.115f),
            ("hfx512", "hfx/Blood_Body_1.png", 512, 0.1f, 0.115f)
        })
        {
            _paintMaterial.SetTexture("_Decal", LoadTexture(Path.Combine(input, painter.Stamp), false));
            RenderTexture painted = PaintLikeEft(garment.Renderers[0], rest[0], shots, painter.Resolution, painter.Smallest, painter.Largest);
            SetDrawn();
            garment.Renderers[0].sharedMaterial.SetTexture(DecalsTexId, painted);
            foreach (var view in views)
            {
                Look(view.Position, view.Target, view.Fov);
                Save(Render(readback), readback, Path.Combine(output, "compare-" + view.Name + "-" + painter.Name + ".jpg"));
            }
            garment.Renderers[0].sharedMaterial.SetTexture(DecalsTexId, Texture2D.blackTexture);
            painted.Release();
        }
        surface.Clear();
        foreach (Shot shot in shots) Apply(garment.Renderers[0], rest[0], shot, surface);
        SetDrawn(surface);
        foreach (float pose in new[] { 0f, 1f })
        {
            garment.Pose(pose);
            foreach (var view in views)
            {
                Look(view.Position, view.Target, view.Fov);
                Save(Render(readback), readback, Path.Combine(output, "compare-" + view.Name + (pose > 0f ? "-shader-bent" : "-shader") + ".jpg"));
            }
        }
        garment.Pose(0f);

        // The same rest-pose records on the lower LOD.
        BodyWoundSurface low = Track(new BodyWoundSurface(garment.Renderers[1], rest[1], BodyWoundSurfaceKind.Fabric));
        foreach (Shot shot in shots) CopyWounds(garment.Renderers[0], rest[0], shot, low);
        garment.Renderers[0].enabled = false;
        garment.Renderers[1].enabled = true;
        SetDrawn(low);
        Look(views[1].Position, views[1].Target, views[1].Fov);
        Save(Render(readback), readback, Path.Combine(output, "compare-far-shader-lod1.jpg"));
        garment.Renderers[1].enabled = false;
        garment.Renderers[0].enabled = true;
        surface.Clear();
    }

    #endregion

    #region Benchmark

    private static void Benchmark(Report report, Garment garment, BodyWoundSurface surface, BodyWoundMesh[] lods, GarmentFixture fixture, Mesh[] meshes,
        Material cloth, Vector3 chest)
    {
        BodyWoundMesh rest = lods[0];
        SkinnedMeshRenderer renderer = garment.Renderers[0];
        var probe = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        Vector3 pointBlank = chest + new Vector3(0f, -0.05f, -0.42f);
        var addTimes = new List<double>();
        foreach (int count in new[] { 1, 16, 64, 128 })
        {
            surface.Clear();
            foreach (Shot shot in MixedShots(chest, count, 100 + count, 0.17f).Take(count))
            {
                if (surface.Count >= count) break;
                Apply(renderer, rest, shot, surface, addTimes);
            }
            Look(pointBlank, chest + new Vector3(0f, -0.05f, 0f), 60f);
            Measure(report, "point-blank-mixed", probe, surface);
        }
        surface.Clear();
        foreach (Shot shot in MixedShots(chest, 64, 5, 0.035f)) Apply(renderer, rest, shot, surface, addTimes);
        Measure(report, "point-blank-one-spot", probe, surface);
        surface.Clear();
        foreach (Shot shot in MixedShots(chest, 64, 6, 0.17f)) Apply(renderer, rest, shot, surface, addTimes);
        Look(chest + new Vector3(0f, 0f, -3f), chest, 50f);
        Measure(report, "three-metres-mixed", probe, surface);

        var crowd = new List<BodyWoundSurface>();
        var crowdLow = new List<BodyWoundSurface>();
        var bodies = new List<Garment>();
        for (int i = 0; i < 20; i++)
        {
            Garment other = CreateGarment(fixture, meshes, cloth, new Vector3(-2.4f + 1.2f * (i % 5), 0f, -0.2f + 0.7f * (i / 5)));
            bodies.Add(other);
            BodyWoundSurface low = Track(new BodyWoundSurface(other.Renderers[1], lods[1], BodyWoundSurfaceKind.Fabric));
            BodyWoundSurface wounds = Track(new BodyWoundSurface(other.Renderers[0], rest, BodyWoundSurfaceKind.Fabric));
            Vector3 otherChest = chest + other.Root.transform.position - garment.Root.transform.position;
            foreach (Shot shot in MixedShots(otherChest, 64, 200 + i, 0.17f))
            {
                Apply(other.Renderers[0], rest, shot, wounds, addTimes);
                CopyWounds(other.Renderers[0], rest, shot, low);
            }
            crowd.Add(wounds);
            crowdLow.Add(low);
        }
        garment.Renderers[0].enabled = false;
        Look(new Vector3(0f, chest.y + 0.5f, -3.6f), new Vector3(0f, chest.y, 0.6f), 60f);
        Measure(report, "twenty-bodies-lod0", probe, crowd.ToArray());
        foreach (Garment body in bodies)
        {
            body.Renderers[0].enabled = false;
            body.Renderers[1].enabled = true;
        }
        Measure(report, "twenty-bodies-lod1", probe, crowdLow.ToArray());
        garment.Renderers[0].enabled = true;
        SetDrawn();
        foreach (Garment body in bodies) UnityEngine.Object.DestroyImmediate(body.Root);
        UnityEngine.Object.DestroyImmediate(probe);
        report.addWoundMeanMs = (float)addTimes.Average();
        report.addWoundWorstMs = (float)addTimes.OrderBy(value => value).ElementAt((int)(addTimes.Count * 0.99));
    }

    /// <summary>Median of interleaved with/without batches; each batch is eight frames closed by a one-pixel readback.</summary>
    private static void Measure(Report report, string scenario, Texture2D probe, params BodyWoundSurface[] surfaces)
    {
        var without = new List<float>();
        var with = new List<float>();
        for (int round = 0; round < 36; round++)
        {
            SetDrawn();
            float baseline = Batch(probe);
            SetDrawn(surfaces);
            float cost = Batch(probe);
            if (round < 6) continue;
            without.Add(baseline);
            with.Add(cost);
        }
        without.Sort();
        with.Sort();
        float a = without[without.Count / 2], b = with[with.Count / 2];
        report.costs.Add(new Cost { scenario = scenario, wounds = surfaces.Sum(surface => surface.Count), baselineMs = a, withMs = b, costMs = b - a });
    }

    private static float Batch(Texture2D probe)
    {
        const int Frames = 8;
        Synchronise(probe);
        long started = Stopwatch.GetTimestamp();
        for (int frame = 0; frame < Frames; frame++) _camera.Render();
        Synchronise(probe, false);
        return (float)((Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency / Frames);
    }

    private static void Synchronise(Texture2D probe, bool render = true)
    {
        if (render) _camera.Render();
        RenderTexture.active = _camera.targetTexture;
        probe.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
        RenderTexture.active = null;
    }

    #endregion

    #region Shots

    private static List<Shot> MixedShots(Vector3 chest, int count, int seed, float spread)
    {
        var random = new System.Random(seed);
        var shots = new List<Shot>();
        for (int i = 0; i < count; i++)
        {
            Vector3 aim = chest + new Vector3(Range(random, -spread, spread), Range(random, -spread, spread * 0.8f) - 0.05f, 0f);
            Vector3 from = aim + new Vector3(Range(random, -0.8f, 0.8f), Range(random, -0.3f, 0.5f), -2f);
            int pick = i % 8;
            // Of eight: four entries, one exit, one through armour, one absorbed, one graze.
            BodyWoundKind kind = pick < 4 ? BodyWoundKind.Entry : (BodyWoundKind)(pick - 3);
            // Every second exit leaves through the back, the others through the front.
            Vector3 origin = kind == BodyWoundKind.Exit && i % 16 < 8 ? aim + (aim - from) : from;
            shots.Add(new Shot(origin, aim - origin, kind, Range(random, 0.35f, 1f), Range(random, 0f, 20f), (uint)random.Next()));
        }
        return shots;
    }

    /// <summary>Adds the wound where the shot meets the mesh; exits go where it leaves.</summary>
    private static void Apply(SkinnedMeshRenderer renderer, BodyWoundMesh rest, in Shot shot, BodyWoundSurface surface, List<double> times = null)
    {
        if (!Raycast(renderer, rest, shot, shot.Kind == BodyWoundKind.Exit, out Hit hit)) return;
        BodyWound wound = ToRest(renderer, rest, shot, hit);
        long started = Stopwatch.GetTimestamp();
        surface.Add(wound);
        times?.Add((Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency);
    }

    private static void CopyWounds(SkinnedMeshRenderer source, BodyWoundMesh rest, in Shot shot, BodyWoundSurface surface)
    {
        if (Raycast(source, rest, shot, shot.Kind == BodyWoundKind.Exit, out Hit hit)) surface.Add(ToRest(source, rest, shot, hit));
    }

    private static BodyWound ToRest(SkinnedMeshRenderer renderer, BodyWoundMesh rest, in Shot shot, in Hit hit)
    {
        int first = hit.Triangle * 3;
        Vector3 center = rest.Positions[rest.Triangles[first]] * hit.Barycentric.x + rest.Positions[rest.Triangles[first + 1]] * hit.Barycentric.y +
            rest.Positions[rest.Triangles[first + 2]] * hit.Barycentric.z;
        BoneWeight weight = renderer.sharedMesh.boneWeights[rest.Triangles[first]];
        Matrix4x4 toRest = (renderer.bones[weight.boneIndex0].localToWorldMatrix * renderer.sharedMesh.bindposes[weight.boneIndex0]).inverse;
        return BodyWound.Create(shot.Kind, center, toRest.MultiplyVector(shot.Direction), Interpolate(rest.Normals, rest, hit),
            toRest.MultiplyVector(Vector3.down).normalized, shot.Volume, shot.Time, shot.Seed);
    }

    private static Vector3[] Bake(SkinnedMeshRenderer renderer, out Vector3[] normals)
    {
        var baked = new Mesh();
        renderer.BakeMesh(baked, true);
        Vector3[] positions = baked.vertices;
        normals = baked.normals;
        Matrix4x4 toWorld = renderer.transform.localToWorldMatrix;
        for (int i = 0; i < positions.Length; i++)
        {
            positions[i] = toWorld.MultiplyPoint3x4(positions[i]);
            normals[i] = toWorld.MultiplyVector(normals[i]).normalized;
        }
        UnityEngine.Object.DestroyImmediate(baked);
        return positions;
    }

    private static Vector3 SkinnedPoint(SkinnedMeshRenderer renderer, BodyWoundMesh rest, in Hit hit)
    {
        Vector3[] positions = Bake(renderer, out _);
        return Interpolate(positions, rest, hit);
    }

    private static Vector3 SkinnedNormal(SkinnedMeshRenderer renderer, BodyWoundMesh rest, in Hit hit)
    {
        Bake(renderer, out Vector3[] normals);
        return Interpolate(normals, rest, hit).normalized;
    }

    private static Vector3 Interpolate(Vector3[] values, BodyWoundMesh rest, in Hit hit)
    {
        int first = hit.Triangle * 3;
        return values[rest.Triangles[first]] * hit.Barycentric.x + values[rest.Triangles[first + 1]] * hit.Barycentric.y +
            values[rest.Triangles[first + 2]] * hit.Barycentric.z;
    }

    private static bool Raycast(SkinnedMeshRenderer renderer, BodyWoundMesh rest, in Shot shot, bool leaving, out Hit hit)
    {
        Vector3[] positions = Bake(renderer, out _);
        hit = default;
        float best = leaving ? float.MinValue : float.MaxValue;
        for (int i = 0; i < rest.Triangles.Length; i += 3)
        {
            Vector3 a = positions[rest.Triangles[i]], e1 = positions[rest.Triangles[i + 1]] - a, e2 = positions[rest.Triangles[i + 2]] - a;
            Vector3 p = Vector3.Cross(shot.Direction, e2);
            float det = Vector3.Dot(e1, p);
            // Unity's winding: a negative dot of the geometric normal and the ray (det > 0) is a front face.
            if (leaving ? det > -1e-10f : det < 1e-10f) continue;
            Vector3 s = shot.Origin - a;
            float u = Vector3.Dot(s, p) / det;
            if (u < 0f || u > 1f) continue;
            Vector3 q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(shot.Direction, q) / det;
            if (v < 0f || u + v > 1f) continue;
            float t = Vector3.Dot(e2, q) / det;
            if (t <= 0f || (leaving ? t <= best : t >= best)) continue;
            best = t;
            hit = new Hit { Triangle = i / 3, Barycentric = new Vector3(1f - u - v, u, v), World = shot.Origin + shot.Direction * t };
        }
        return best != float.MinValue && best != float.MaxValue;
    }

    #endregion

    #region Rendering

    /// <summary>
    /// EFT's <c>TextureDecalsPainter</c>: a stamp of random half size and 0.4 m projector height, projected
    /// along the hit normal into one texture in UV space. The final blend onto the cloth is approximated.
    /// </summary>
    private static RenderTexture PaintLikeEft(SkinnedMeshRenderer renderer, BodyWoundMesh rest, List<Shot> shots, int resolution, float smallest, float largest)
    {
        var texture = new RenderTexture(resolution, resolution, 0, RenderTextureFormat.ARGB32) { name = "EFT painter " + resolution, useMipMap = false };
        texture.Create();
        var random = new System.Random(1);
        var buffer = new CommandBuffer();
        buffer.SetRenderTarget(texture);
        buffer.ClearRenderTarget(false, true, Color.clear);
        Graphics.ExecuteCommandBuffer(buffer);
        foreach (Shot shot in shots)
        {
            if (!Raycast(renderer, rest, shot, shot.Kind == BodyWoundKind.Exit, out Hit hit)) continue;
            Vector3 up = SkinnedNormal(renderer, rest, hit);
            Vector3 right = Vector3.Cross(up, Mathf.Abs(up.y) > 0.999f ? Vector3.right : Vector3.up).normalized;
            Vector3 forward = Vector3.Cross(up, right).normalized;
            float size = Range(random, smallest, largest);
            buffer.Clear();
            buffer.SetGlobalVector("_Right", new Vector4(right.x, right.y, right.z, size));
            buffer.SetGlobalVector("_Up", new Vector4(up.x, up.y, up.z, 0.4f));
            buffer.SetGlobalVector("_Fwd", new Vector4(forward.x, forward.y, forward.z, size));
            buffer.SetGlobalVector("_Point", hit.World);
            buffer.SetRenderTarget(texture);
            buffer.DrawRenderer(renderer, _paintMaterial, 0, 0);
            Graphics.ExecuteCommandBuffer(buffer);
        }
        buffer.Release();
        return texture;
    }

    private static BodyWoundSurface Track(BodyWoundSurface surface)
    {
        Drawn.Add(surface);
        return surface;
    }

    private static void SetDrawn(params BodyWoundSurface[] surfaces)
    {
        if (_commands != null)
        {
            _camera.RemoveCommandBuffer(DrawEvent, _commands);
            _commands.Release();
            _commands = null;
        }
        if (surfaces.Length == 0) return;
        _commands = new CommandBuffer { name = "Rupture body wounds (fixture)" };
        _commands.GetTemporaryRT(NormalsCopyId, -1, -1);
        _commands.Blit(BuiltinRenderTextureType.GBuffer2, NormalsCopyId);
        _commands.SetRenderTarget(new RenderTargetIdentifier[]
        {
            BuiltinRenderTextureType.GBuffer0, BuiltinRenderTextureType.GBuffer1, BuiltinRenderTextureType.GBuffer2, BuiltinRenderTextureType.CameraTarget
        }, BuiltinRenderTextureType.CameraTarget);
        foreach (BodyWoundSurface surface in surfaces)
        {
            surface.Upload();
            surface.AppendDraw(_commands, _woundMaterial);
        }
        _commands.ReleaseTemporaryRT(NormalsCopyId);
        _camera.AddCommandBuffer(DrawEvent, _commands);
    }

    private static Color32[] Render(Texture2D readback)
    {
        foreach (BodyWoundSurface surface in Drawn) surface.Upload();
        _camera.Render();
        RenderTexture.active = _camera.targetTexture;
        readback.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
        readback.Apply(false);
        RenderTexture.active = null;
        return readback.GetPixels32();
    }

    private static void Look(Vector3 position, Vector3 target, float fieldOfView)
    {
        _camera.transform.position = position;
        _camera.transform.LookAt(target);
        _camera.fieldOfView = fieldOfView;
        _camera.nearClipPlane = 0.02f;
    }

    private static void SetTime(float time)
    {
        Shader.SetGlobalFloat(BloodSplatRenderer.TimeId, time);
        Shader.SetGlobalFloat(BloodSplatRenderer.DryTimeId, 300f);
    }

    #endregion

    #region Scene

    private static Garment CreateGarment(GarmentFixture fixture, Mesh[] meshes, Material cloth, Vector3 position)
    {
        var garment = new Garment { Root = new GameObject("Garment"), Renderers = new SkinnedMeshRenderer[meshes.Length] };
        // The fixture's mesh space is Z-up and faces -Y; the camera looks along +Z.
        Matrix4x4 meshToWorld = Matrix4x4.TRS(position, Quaternion.Euler(0f, 180f, 0f) * Quaternion.Euler(-90f, 0f, 0f), Vector3.one);
        garment.Root.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, 180f, 0f));
        for (int r = 0; r < meshes.Length; r++)
        {
            RendererFixture source = fixture.Renderers[r];
            Matrix4x4[] bindposes = meshes[r].bindposes;
            var bones = new Transform[source.BonePaths.Length];
            foreach (int index in Enumerable.Range(0, bones.Length).OrderBy(i => source.BonePaths[i].Length))
            {
                string path = source.BonePaths[index];
                if (!garment.Bones.TryGetValue(path, out Transform bone))
                {
                    bone = new GameObject(path.Substring(path.LastIndexOf('/') + 1)).transform;
                    Transform parent = garment.Root.transform;
                    for (int cut = path.LastIndexOf('/'); cut > 0; cut = path.LastIndexOf('/', cut - 1))
                        if (garment.Bones.TryGetValue(path.Substring(0, cut), out Transform ancestor)) { parent = ancestor; break; }
                    Matrix4x4 world = meshToWorld * bindposes[index].inverse;
                    bone.SetParent(parent, true);
                    bone.SetPositionAndRotation(world.GetColumn(3), world.rotation);
                    garment.Bones[path] = bone;
                    garment.RestRotations[bone] = bone.localRotation;
                }
                bones[index] = bone;
            }
            var host = new GameObject(source.Renderer);
            host.transform.SetParent(garment.Root.transform, false);
            SkinnedMeshRenderer renderer = host.AddComponent<SkinnedMeshRenderer>();
            renderer.sharedMesh = meshes[r];
            renderer.bones = bones;
            renderer.rootBone = garment.Bone("Base HumanPelvis");
            renderer.localBounds = new Bounds(Vector3.zero, Vector3.one * 3f);
            renderer.sharedMaterials = Enumerable.Repeat(cloth, meshes[r].subMeshCount).ToArray();
            renderer.updateWhenOffscreen = true;
            renderer.forceMatrixRecalculationPerRender = true;
            renderer.enabled = r == 0;
            garment.Renderers[r] = renderer;
        }
        return garment;
    }

    private static Material CreateCloth(string input)
    {
        var cloth = new Material(Require("Rupture/EftClothFixture"));
        cloth.SetTexture("_MainTex", LoadTexture(Path.Combine(input, GarmentId + "_d.png"), false));
        cloth.SetTexture("_BumpMap", LoadTexture(Path.Combine(input, GarmentId + "_n.png"), true));
        cloth.SetTexture(DecalsTexId, Texture2D.blackTexture);
        return cloth;
    }

    private static Texture2D LoadTexture(string path, bool linear)
    {
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear) { anisoLevel = 8 };
        if (!texture.LoadImage(File.ReadAllBytes(path))) throw new InvalidDataException("Cannot read " + path);
        return texture;
    }

    private static Shader Require(string name)
    {
        Shader shader = Shader.Find(name);
        if (shader == null || ShaderUtil.ShaderHasError(shader))
        {
            string messages = shader == null ? "missing" : string.Join("; ", ShaderUtil.GetShaderMessages(shader).Select(message => message.message + " @" + message.line));
            throw new InvalidOperationException(name + ": " + messages);
        }
        return shader;
    }

    private static void Expect(Report report, string name, bool passed, string detail)
    {
        report.checks.Add(new Check { name = name, passed = passed, detail = detail });
        Debug.Log((passed ? "PASS: " : "FAIL: ") + name + ": " + detail);
    }

    private static void Save(Color32[] pixels, Texture2D readback, string path) => File.WriteAllBytes(path, readback.EncodeToJPG(92));

    private static void SavePng(RenderTexture source, string path)
    {
        var copy = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false, true);
        RenderTexture.active = source;
        copy.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
        RenderTexture.active = null;
        Color32[] pixels = copy.GetPixels32();
        for (int i = 0; i < pixels.Length; i++) pixels[i].a = 255;
        copy.SetPixels32(pixels);
        File.WriteAllBytes(path, copy.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(copy);
    }

    private static bool IsMarker(Color32 pixel) => pixel.g > 180 && pixel.g > pixel.r + 40 && pixel.g > pixel.b + 40;

    private static int Difference(Color32 a, Color32 b) => Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b);

    private static float Range(System.Random random, float low, float high) => low + (float)random.NextDouble() * (high - low);

    #endregion
}
}
#endif
