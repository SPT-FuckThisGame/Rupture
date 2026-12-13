#if UNITY_EDITOR
using System;
using Rupture.Dismemberment.Classes.BloodStreams;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace Rupture.UnityPreview.BloodStreams
{
/// <summary>
/// Deterministic test scene for <c>Rupture/ProceduralBlood</c>: floor, wall, ramp, curb
/// and crate with normal-mapped materials, lit like a daytime interior, plus a fixed
/// scenario of impact splats, a walking heavy-bleed trail ending in a pool, a wall
/// spatter with runs, a pool on the ramp and a pool at a curb edge.
/// </summary>
internal static class ProceduralBloodScene
{
    internal const string RootName = "Rupture Procedural Blood Fixture";
    /// <summary>Blood-clock time at which the floor spatter (view "spatter") lands.</summary>
    internal const float FloorSpatterSpawn = 2f;

    /// <summary>A named viewpoint for captures and the window's camera buttons.</summary>
    internal readonly struct View
    {
        internal readonly string Name;
        internal readonly Vector3 Position;
        internal readonly Vector3 Target;
        internal readonly float FieldOfView;

        internal View(string name, Vector3 position, Vector3 target, float fieldOfView)
        {
            Name = name;
            Position = position;
            Target = target;
            FieldOfView = fieldOfView;
        }
    }

    internal static readonly View[] Views =
    {
        new View("overview", new Vector3(0f, 6f, -8.5f), new Vector3(0f, 0f, -0.3f), 50f),
        new View("splats", new Vector3(-2.5f, 1.0f, 0.1f), new Vector3(-2.5f, 0f, 1.5f), 40f),
        new View("trail", new Vector3(-1.6f, 3.2f, -5.8f), new Vector3(-1.6f, 0f, -2.0f), 45f),
        new View("pool", new Vector3(0.5f, 1.5f, -4.3f), new Vector3(0.5f, 0f, -2.6f), 40f),
        new View("wall", new Vector3(0.6f, 1.25f, 1.3f), new Vector3(0.6f, 0.95f, 3f), 45f),
        new View("spatter", new Vector3(0.6f, 1.4f, -0.5f), new Vector3(0.6f, 0f, 1.1f), 45f),
        new View("ramp", new Vector3(1.0f, 1.8f, -2.4f), new Vector3(2.6f, 0.75f, -0.5f), 45f),
        new View("curb", new Vector3(-2.6f, 1.1f, -2.3f), new Vector3(-2.6f, 0.1f, -3.6f), 45f),
        new View("tracks", new Vector3(1.2f, 1.8f, -1.3f), new Vector3(2.1f, 0f, -3.2f), 45f),
        new View("smear", new Vector3(-2.9f, 1.6f, -1.7f), new Vector3(-2.9f, 0f, 0.2f), 45f),
    };

    /// <summary>Creates the fixture root (not saved with the scene) and sets deferred, gamma-space rendering.</summary>
    internal static GameObject Build()
    {
        DestroyExisting();
        UseEftRenderingSettings();
        var root = new GameObject(RootName) { hideFlags = HideFlags.DontSave };

        Material concrete = CreateMaterial("Fixture concrete", new Color(0.46f, 0.45f, 0.43f), 0.12f, 7f, 0.5f, 11);
        Material plaster = CreateMaterial("Fixture plaster", new Color(0.62f, 0.6f, 0.55f), 0.2f, 14f, 0.25f, 23);
        Material plate = CreateMaterial("Fixture plate", new Color(0.33f, 0.34f, 0.35f), 0.35f, 4f, 0.8f, 37);

        CreateBox(root, "Floor", new Vector3(0f, -0.1f, 0f), new Vector3(10f, 0.2f, 10f), Quaternion.identity, concrete);
        CreateBox(root, "Wall", new Vector3(0f, 1.5f, 3.1f), new Vector3(10f, 3f, 0.2f), Quaternion.identity, plaster);
        CreateBox(root, "Ramp", new Vector3(2.8f, 0.7f, -0.5f), new Vector3(3f, 0.2f, 2f), Quaternion.Euler(0f, 0f, 30f), plate);
        CreateBox(root, "Curb", new Vector3(-2.6f, 0.075f, -3.6f), new Vector3(1.6f, 0.15f, 0.5f), Quaternion.identity, concrete);
        CreateBox(root, "Crate", new Vector3(3f, 0.4f, 2f), new Vector3(0.8f, 0.8f, 0.8f), Quaternion.Euler(0f, 20f, 0f), plate);

        var sun = new GameObject("Sun") { hideFlags = HideFlags.DontSave };
        sun.transform.SetParent(root.transform, false);
        sun.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
        Light sunLight = sun.AddComponent<Light>();
        sunLight.type = LightType.Directional;
        sunLight.intensity = 1.05f;
        sunLight.color = new Color(1f, 0.96f, 0.9f);
        sunLight.shadows = LightShadows.Soft;

        var lamp = new GameObject("Lamp") { hideFlags = HideFlags.DontSave };
        lamp.transform.SetParent(root.transform, false);
        lamp.transform.position = new Vector3(0.3f, 2.2f, 1.6f);
        Light lampLight = lamp.AddComponent<Light>();
        lampLight.type = LightType.Point;
        lampLight.range = 7f;
        lampLight.intensity = 1.3f;
        lampLight.color = new Color(1f, 0.85f, 0.7f);

        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.46f, 0.5f, 0.56f);
        RenderSettings.ambientEquatorColor = new Color(0.36f, 0.35f, 0.33f);
        RenderSettings.ambientGroundColor = new Color(0.2f, 0.19f, 0.17f);
        CaptureReflections(root);

        var cameraObject = new GameObject("Fixture Camera") { hideFlags = HideFlags.DontSave };
        cameraObject.transform.SetParent(root.transform, false);
        Camera camera = cameraObject.AddComponent<Camera>();
        camera.renderingPath = RenderingPath.DeferredShading;
        camera.allowHDR = true;
        camera.allowMSAA = false;
        camera.nearClipPlane = 0.05f;
        camera.farClipPlane = 200f;
        camera.depthTextureMode |= DepthTextureMode.Depth;
        Frame(camera, Views[0]);

        root.AddComponent<ProceduralBloodPreview>();
        Physics.SyncTransforms();
        return root;
    }

    internal static void DestroyExisting()
    {
        GameObject existing = GameObject.Find(RootName);
        if (existing != null) UnityEngine.Object.DestroyImmediate(existing);
    }

    internal static void Frame(Camera camera, in View view)
    {
        camera.transform.position = view.Position;
        camera.transform.LookAt(view.Target);
        camera.fieldOfView = view.FieldOfView;
    }

    /// <summary>EFT renders deferred in gamma space with HDR; match it for the camera and the scene view.</summary>
    private static void UseEftRenderingSettings()
    {
        if (PlayerSettings.colorSpace != ColorSpace.Gamma) PlayerSettings.colorSpace = ColorSpace.Gamma;
        foreach (GraphicsTier tier in new[] { GraphicsTier.Tier1, GraphicsTier.Tier2, GraphicsTier.Tier3 })
        {
            TierSettings settings = EditorGraphicsSettings.GetTierSettings(BuildTargetGroup.Standalone, tier);
            if (settings.renderingPath == RenderingPath.DeferredShading && settings.hdr) continue;
            settings.renderingPath = RenderingPath.DeferredShading;
            settings.hdr = true;
            EditorGraphicsSettings.SetTierSettings(BuildTargetGroup.Standalone, tier, settings);
        }
    }

    #region Scenario

    /// <summary>Fills <paramref name="renderer"/> with the fixed scenario. Requires the scene from <see cref="Build"/>.</summary>
    internal static void Populate(BloodSplatRenderer renderer)
    {
        renderer.Clear();
        var random = new System.Random(20261213);
        uint seed = 1;

        // A: impact angle series on the floor (perpendicular to grazing), plus a fine spatter field.
        float[] stretches = { 1f, 1.4f, 2f, 3f, 4.5f };
        for (int i = 0; i < stretches.Length; i++)
            AddOnFloor(renderer, new Vector3(-3.5f + i * 0.5f, 0f, 1.2f), Vector3.right, 0.045f, stretches[i], 0.45f, 0.5f, seed++);
        for (int i = 0; i < 40; i++)
        {
            var point = new Vector3(-3.6f + (float)random.NextDouble() * 2.4f, 0f, 1.6f + (float)random.NextDouble() * 0.6f);
            float angle = (float)random.NextDouble() * Mathf.PI * 2f;
            AddOnFloor(renderer, point, new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)), 0.008f + 0.018f * (float)random.NextDouble(),
                1f + 2.5f * (float)random.NextDouble(), 0.15f + 0.4f * (float)random.NextDouble(), 0.3f + (float)random.NextDouble(), seed++);
        }

        // B: a heavily bleeding bot walking about 5 m, pulsing, then stopping at C.
        const int TrailDrops = 46;
        for (int i = 0; i < TrailDrops; i++)
        {
            float t = i / (float)(TrailDrops - 1);
            Vector3 point = TrailPoint(t);
            Vector3 tangent = (TrailPoint(Mathf.Min(1f, t + 0.01f)) - TrailPoint(Mathf.Max(0f, t - 0.01f))).normalized;
            bool pulse = i % 7 == 3;
            float radius = pulse ? 0.05f : 0.012f + 0.02f * (float)random.NextDouble();
            Vector3 jitter = new Vector3((float)random.NextDouble() - 0.5f, 0f, (float)random.NextDouble() - 0.5f) * 0.12f;
            AddOnFloor(renderer, point + jitter, tangent, radius, 1.2f + 0.9f * (float)random.NextDouble(), pulse ? 0.7f : 0.3f,
                1f + 18f * t, seed++);
        }

        // C: the bot stops and bleeds out: drips land first, then the growing pool covers them.
        // In game the emitter merges drips into the pool record instead of adding them.
        Vector3 poolCenter = TrailPoint(1f);
        for (int i = 0; i < 6; i++)
        {
            var offset = new Vector3((float)random.NextDouble() - 0.5f, 0f, (float)random.NextDouble() - 0.5f) * 0.35f;
            AddOnFloor(renderer, poolCenter + offset, Vector3.down, 0.025f, 1f, 0.5f, 18f + i * 0.25f, seed++);
        }
        AddPool(renderer, poolCenter, Vector3.down, 0.55f, 19f, 25f, seed++);

        // D: through-shot exit spatter on the wall: an oblique heavy spray with runs, and a
        // lighter perpendicular one beside it.
        Vector3 spatterHit = Cast(new Vector3(1.0f, 1.3f, 1.5f), Vector3.forward, out Vector3 spatterNormal);
        Add(renderer, Spatter(spatterHit, spatterNormal, new Vector3(1f, 0.25f, 0.6f), 0.45f, 1.5f, 1f, 3f, seed++));
        spatterHit = Cast(new Vector3(-0.1f, 1.55f, 1.5f), Vector3.forward, out spatterNormal);
        Add(renderer, Spatter(spatterHit, spatterNormal, Vector3.forward, 0.3f, 1f, 0.6f, 3f, seed++));

        // H: grazing through-shot spray on the floor, thrown forward.
        spatterHit = Cast(new Vector3(0.6f, 2f, 1.0f), Vector3.down, out spatterNormal);
        Add(renderer, Spatter(spatterHit, spatterNormal, new Vector3(0.3f, -0.4f, 1f), 0.55f, 2.2f, 0.9f, FloorSpatterSpawn, seed++));

        // E: ramp: a pool drifting downhill and a heavy splat that runs.
        Vector3 rampPoint = Cast(new Vector3(2.8f, 3f, -0.5f), Vector3.down, out Vector3 rampNormal);
        AddPool(renderer, rampPoint, Vector3.down, 0.35f, 6f, 12f, seed++, rampNormal);
        Vector3 rampSplat = Cast(new Vector3(3.2f, 3f, -1.0f), Vector3.down, out Vector3 rampSplatNormal);
        Add(renderer, Splat(rampSplat, rampSplatNormal, new Vector3(0.3f, -1f, 0.2f), 0.06f, 1.3f, 0.9f, 4f, seed++));

        // F: pool on the curb top reaching its edge: must stop at the edge, not continue on the floor.
        Vector3 curbPoint = Cast(new Vector3(-2.6f, 2f, -3.45f), Vector3.down, out Vector3 curbNormal);
        AddPool(renderer, curbPoint, Vector3.down, 0.3f, 2f, 8f, seed++, curbNormal);

        // G: a splat at the crate's foot: the crate's vertical side must stay clean.
        AddOnFloor(renderer, new Vector3(2.35f, 0f, 1.6f), new Vector3(1f, 0f, 0.3f), 0.07f, 1.8f, 0.8f, 2f, seed++);

        // I: someone walks out of pool C: alternating prints, each sole running out of blood on its own.
        Vector3 walk = new Vector3(1f, 0f, -0.35f).normalized;
        Vector3 across = Vector3.Cross(Vector3.up, walk);
        float bloodLeft = 1f, bloodRight = 1f;
        for (int step = 0; step < 6; step++)
        {
            bool left = (step & 1) == 0;
            Vector3 foot = poolCenter + walk * (0.55f + 0.6f * step) + across * (left ? 0.09f : -0.09f);
            Vector3 hit = Cast(foot + Vector3.up * 2f, Vector3.down, out Vector3 normal);
            float blood = left ? bloodLeft : bloodRight;
            Add(renderer, Footprint(hit, normal, walk, 0.29f, left, blood, step == 3 ? 0.8f : 0.1f, 30f + step * 0.5f, seed++));
            if (left) bloodLeft *= 0.7f;
            else bloodRight *= 0.7f;
        }

        // J: a body dragged about 2 m along a bending path: joined smear segments written by the
        // in-game writer, heavy at first, thinning out.
        var smears = new BloodStainWriter(renderer);
        Vector3 dragFrom = Cast(new Vector3(-3.6f, 2f, -0.6f), Vector3.down, out _);
        long joint = 0;
        for (int segment = 0; segment < 5; segment++)
        {
            float heading = 0.9f - 0.22f * segment;
            Vector3 to = Cast(dragFrom + new Vector3(Mathf.Cos(heading), 0f, Mathf.Sin(heading)) * 0.45f + Vector3.up * 2f, Vector3.down, out Vector3 normal);
            joint = smears.AddSmear(dragFrom, to, normal, 0.34f, 1f - segment * 0.15f, Mix(seed++), 12f + segment * 0.6f, joint);
            dragFrom = to;
        }
    }

    private static Vector3 TrailPoint(float t)
    {
        return new Vector3(-4f + 4.5f * t, 0f, -1.5f - 1.1f * t + 0.35f * Mathf.Sin(t * 3f));
    }

    private static void AddOnFloor(BloodSplatRenderer renderer, Vector3 point, Vector3 travel, float radius, float stretch, float volume,
        float spawn, uint seed)
    {
        Vector3 hit = Cast(point + Vector3.up * 2f, Vector3.down, out Vector3 normal);
        Add(renderer, Splat(hit, normal, travel, radius, stretch, volume, spawn, seed));
    }

    private static void AddPool(BloodSplatRenderer renderer, Vector3 point, Vector3 travel, float radius, float spawn, float growth, uint seed,
        Vector3? normal = null)
    {
        Vector3 hit = point;
        Vector3 surface = normal ?? Vector3.up;
        if (normal == null) hit = Cast(point + Vector3.up * 2f, Vector3.down, out surface);
        Add(renderer, Pool(hit, surface, travel, radius, spawn, growth, seed));
    }

    private static void Add(BloodSplatRenderer renderer, in BloodSplat splat)
    {
        renderer.Add(splat);
    }

    #endregion

    #region Record helpers

    internal static BloodSplat Splat(Vector3 point, Vector3 normal, Vector3 travel, float radius, float stretch, float volume, float spawn, uint seed)
    {
        return new BloodSplat
        {
            Position = point, Normal = normal, Flow = travel, Radius = radius, Stretch = stretch, Volume = volume,
            SpawnTime = spawn, Seed = Mix(seed), Kind = BloodSplat.KindSplat
        };
    }

    internal static BloodSplat Pool(Vector3 point, Vector3 normal, Vector3 travel, float radius, float spawn, float growth, uint seed)
    {
        return new BloodSplat
        {
            Position = point, Normal = normal, Flow = travel, Radius = radius, Stretch = 1f, Volume = 1f, Growth = growth,
            SpawnTime = spawn, Seed = Mix(seed), Kind = BloodSplat.KindPool
        };
    }

    internal static BloodSplat Spatter(Vector3 point, Vector3 normal, Vector3 travel, float extent, float stretch, float volume, float spawn, uint seed)
    {
        return new BloodSplat
        {
            Position = point, Normal = normal, Flow = travel, Radius = extent, Stretch = stretch, Volume = volume,
            SpawnTime = spawn, Seed = Mix(seed), Kind = BloodSplat.KindSpatter
        };
    }

    internal static BloodSplat Footprint(Vector3 point, Vector3 normal, Vector3 walk, float footLength, bool left, float blood, float slip,
        float spawn, uint seed)
    {
        return new BloodSplat
        {
            Position = point, Normal = normal, Flow = walk, Radius = footLength * 0.5f, Volume = blood, Stretch = 1f + slip,
            Side = left ? -1f : 1f, SpawnTime = spawn, Seed = Mix(seed), Kind = BloodSplat.KindFootprint
        };
    }

    internal static BloodSplat Smear(Vector3 from, Vector3 to, Vector3 normal, float width, float blood, float spawn, uint seed)
    {
        Vector3 stroke = to - from;
        return new BloodSplat
        {
            Position = to, Normal = normal, Flow = stroke.normalized, Radius = width * 0.5f, Length = stroke.magnitude, Volume = blood,
            Side = BloodSplat.FreeEnd, HeadCut = BloodSplat.FreeEnd,
            Stretch = 1f, SpawnTime = spawn, Seed = Mix(seed), Kind = BloodSplat.KindSmear
        };
    }

    /// <summary>Raycasts the fixture geometry; the scenario is invalid if it misses.</summary>
    internal static Vector3 Cast(Vector3 origin, Vector3 direction, out Vector3 normal)
    {
        if (!Physics.Raycast(origin, direction, out RaycastHit hit, 10f))
            throw new InvalidOperationException("Fixture raycast from " + origin + " missed the scene.");
        normal = hit.normal;
        return hit.point;
    }

    private static uint Mix(uint value)
    {
        value ^= value >> 16;
        value *= 0x7feb352d;
        value ^= value >> 15;
        value *= 0x846ca68b;
        value ^= value >> 16;
        return value;
    }

    #endregion

    #region Geometry and materials

    private static void CreateBox(GameObject root, string name, Vector3 position, Vector3 size, Quaternion rotation, Material material)
    {
        GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
        box.name = name;
        box.hideFlags = HideFlags.DontSave;
        box.transform.SetParent(root.transform, false);
        box.transform.SetPositionAndRotation(position, rotation);
        box.transform.localScale = size;
        box.isStatic = true;
        var renderer = box.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        // World-space tiling so every surface keeps the same texel density.
        var block = new MaterialPropertyBlock();
        block.SetVector("_MainTex_ST", new Vector4(Mathf.Max(size.x, size.z) / 2f, Mathf.Max(size.y, size.z) / 2f, 0f, 0f));
        renderer.SetPropertyBlock(block);
    }

    private static Material CreateMaterial(string name, Color tint, float smoothness, float frequency, float bumpiness, int seed)
    {
        const int Size = 256;
        var albedo = new Texture2D(Size, Size, TextureFormat.RGBA32, true) { name = name + " albedo", hideFlags = HideFlags.DontSave, wrapMode = TextureWrapMode.Repeat };
        var normals = new Texture2D(Size, Size, TextureFormat.RGBA32, true, true) { name = name + " normals", hideFlags = HideFlags.DontSave, wrapMode = TextureWrapMode.Repeat };
        var heights = new float[Size * Size];
        for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
            heights[y * Size + x] = TileableNoise(x, y, Size, frequency, seed);
        var colours = new Color32[Size * Size];
        var packed = new Color32[Size * Size];
        for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
        {
            float h = heights[y * Size + x];
            float speck = TileableNoise(x, y, Size, frequency * 6f, seed + 5);
            colours[y * Size + x] = (Color32)(tint * (0.82f + 0.3f * h + 0.12f * (speck - 0.5f)));
            float dx = heights[y * Size + (x + 1) % Size] - heights[y * Size + (x + Size - 1) % Size];
            float dy = heights[((y + 1) % Size) * Size + x] - heights[((y + Size - 1) % Size) * Size + x];
            Vector3 n = new Vector3(-dx * bumpiness * 6f, -dy * bumpiness * 6f, 1f).normalized;
            packed[y * Size + x] = new Color32((byte)((n.x * 0.5f + 0.5f) * 255f), (byte)((n.y * 0.5f + 0.5f) * 255f), 255, 255);
        }
        albedo.SetPixels32(colours);
        albedo.Apply(true);
        normals.SetPixels32(packed);
        normals.Apply(true);

        var material = new Material(Shader.Find("Standard")) { name = name, hideFlags = HideFlags.DontSave };
        material.SetTexture("_MainTex", albedo);
        material.SetTexture("_BumpMap", normals);
        material.SetFloat("_Glossiness", smoothness);
        material.SetFloat("_Metallic", 0f);
        material.EnableKeyword("_NORMALMAP");
        return material;
    }

    /// <summary>Periodic value-noise fBm in [0, 1]: every octave's lattice divides the texture, so it tiles seamlessly.</summary>
    private static float TileableNoise(int x, int y, int size, float frequency, int seed)
    {
        int cells = Mathf.Max(1, Mathf.RoundToInt(frequency));
        float sum = 0f, amplitude = 0.5f, total = 0f;
        for (int octave = 0; octave < 4; octave++)
        {
            float fx = x / (float)size * cells, fy = y / (float)size * cells;
            int ix = Mathf.FloorToInt(fx), iy = Mathf.FloorToInt(fy);
            float tx = fx - ix, ty = fy - iy;
            tx = tx * tx * (3f - 2f * tx);
            ty = ty * ty * (3f - 2f * ty);
            int salt = seed * 131 + octave;
            float bottom = Mathf.Lerp(Lattice(ix, iy, cells, salt), Lattice(ix + 1, iy, cells, salt), tx);
            float top = Mathf.Lerp(Lattice(ix, iy + 1, cells, salt), Lattice(ix + 1, iy + 1, cells, salt), tx);
            sum += amplitude * Mathf.Lerp(bottom, top, ty);
            total += amplitude;
            amplitude *= 0.5f;
            cells *= 2;
        }
        return sum / total;
    }

    private static float Lattice(int x, int y, int period, int salt)
    {
        x = (x % period + period) % period;
        y = (y % period + period) % period;
        return Mix((uint)(x * 73856093 ^ y * 19349663 ^ salt * 83492791)) / 4294967296f;
    }

    /// <summary>
    /// Sky plus a static cubemap of the room as the default reflection, so glossy blood
    /// reflects its surroundings the way EFT's reflection probes make it.
    /// </summary>
    private static void CaptureReflections(GameObject root)
    {
        RenderSettings.skybox = new Material(Shader.Find("Skybox/Procedural")) { hideFlags = HideFlags.DontSave };
        var capture = new GameObject("Reflection capture") { hideFlags = HideFlags.DontSave };
        capture.transform.SetParent(root.transform, false);
        capture.transform.position = new Vector3(0f, 1.4f, 0f);
        Camera camera = capture.AddComponent<Camera>();
        camera.enabled = false;
        camera.nearClipPlane = 0.05f;
        camera.farClipPlane = 200f;
        var cubemap = new Cubemap(128, TextureFormat.RGBA32, true) { name = "Fixture reflections", hideFlags = HideFlags.DontSave };
        if (!camera.RenderToCubemap(cubemap)) throw new InvalidOperationException("Fixture reflection capture failed.");
        cubemap.Apply(true);
        UnityEngine.Object.DestroyImmediate(capture);
        RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
        RenderSettings.customReflectionTexture = cubemap;
        DynamicGI.UpdateEnvironment();
    }

    #endregion
}
}
#endif
