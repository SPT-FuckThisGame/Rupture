using System;
using System.Collections.Generic;
using System.Diagnostics;
using Comfort.Common;
using DeferredDecals;
using EFT;
using EFT.CameraControl;
using HarmonyLib;
using Systems.Effects;
using UnityEngine;
using MeshData = DeferredDecals.DeferredDecalRenderer.ManagedMesh;

namespace Rupture.Dismemberment.Classes.BloodStreams;

/// <summary>
/// Debug stress test for comparing the GPU cost of EFT's blood decals with Rupture's procedural
/// blood. It paints a given number of stains spread evenly over every world surface inside a sphere
/// around the camera, and can clear both kinds again. The points come from a fixed seed, so painting
/// both kinds from the same spot puts them in the same places.
/// </summary>
/// <remarks>
/// Main thread only. Runs only from the configuration buttons; allocations and the raycast hitch
/// are debug cost. Even spread: ray origins uniform in the sphere with uniform directions give first
/// hits uniform per surface area (isotropic uniform lines), apart from corners and occluded pockets.
/// </remarks>
internal static class BloodStressTest
{
    private const int Seed = 0x5EED;
    private const int AttemptsPerStain = 24;
    /// <summary>Every fourth stain is a body-hit splash (EFT environment blood); the rest are bleeding drops.</summary>
    private const int BurstEvery = 4;
    private const float MaximumDecalHalfSize = 0.4f;
    /// <summary>
    /// Splat radius per EFT decal half size. A splat's core is a disc of its radius, with crown spikes
    /// and satellite drops out to about 2.7 radii; EFT's texture fills part of its 2 x size square. At
    /// 0.6 both cover about the same blood area; at 1 the splats would be several times larger.
    /// </summary>
    private const float SplatRadiusPerDecalSize = 0.6f;
    private static readonly AccessTools.FieldRef<DeferredDecalRenderer, Dictionary<Material, MeshData>> Meshes =
        AccessTools.FieldRefAccess<DeferredDecalRenderer, Dictionary<Material, MeshData>>("_meshesDict");
    private static readonly List<Vector3> Points = new List<Vector3>();
    private static readonly List<Vector3> Normals = new List<Vector3>();

    /// <summary>One line about the last button press, shown under the buttons.</summary>
    internal static string LastResult { get; private set; } = "";

    /// <summary>Paints <paramref name="count"/> stains with EFT's static blood decals.</summary>
    internal static void PaintVanilla(int count, float radius) => Run(() =>
    {
        DeferredDecalRenderer decals = Decals();
        if (decals == null) return "EFT decals are unavailable (not in a raid).";
        var watch = Stopwatch.StartNew();
        if (!Sample(count, radius, out string failure)) return failure;
        Effects effects = Singleton<Effects>.Instance;
        using (BloodDecalBatch.Begin())
            for (int index = 0; index < Points.Count; index++)
            {
                if (index % BurstEvery == 0) effects.EmitBloodOnEnvironment(Points[index], Normals[index]);
                else effects.EmitBleeding(Points[index], Normals[index]);
            }
        int capacity = decals._maxDecals;
        return "EFT: " + Points.Count + " decals in " + radius.ToString("0.#") + " m, " + watch.ElapsedMilliseconds + " ms" +
            (Points.Count > capacity ? "; only the newest " + capacity + " stay (Maximum Ground Decals, shared with bullet holes)." : ".");
    });

    /// <summary>Paints <paramref name="count"/> procedural splats covering about as much as EFT's blood decals.</summary>
    internal static void PaintProcedural(int count, float radius) => Run(() =>
    {
        if (!EnvironmentBlood.TryGetWriter(out BloodStainWriter writer))
            return "Procedural blood is off or not ready (enable Procedural Environment Blood, in a raid).";
        var watch = Stopwatch.StartNew();
        if (!Sample(count, radius, out string failure)) return failure;
        DeferredDecalRenderer decals = Decals();
        Vector2 dropSize = decals?._bleedingDecal != null ? decals._bleedingDecal.DecalSize : new Vector2(0.1f, 0.15f);
        Vector2 burstSize = decals?._environmentBlood != null ? decals._environmentBlood.DecalSize : dropSize;
        var random = new System.Random(Seed ^ 0x51A7);
        float now = Time.realtimeSinceStartup;
        for (int index = 0; index < Points.Count; index++)
        {
            bool burst = index % BurstEvery == 0;
            Vector2 size = burst ? burstSize : dropSize;
            float splat = SplatRadiusPerDecalSize * Mathf.Min(Mathf.Lerp(size.x, size.y, (float)random.NextDouble()), MaximumDecalHalfSize);
            Vector3 normal = Normals[index];
            Vector3 slide = Vector3.Cross(normal, Direction(random)) * (2f * (float)random.NextDouble());
            writer.AddSplat(Points[index], normal, slide - normal * 4f, splat, burst ? 0.9f : 0.6f, (uint)random.Next(), now, 0f);
        }
        int capacity = writer.Renderer.Capacity;
        return "Rupture: " + Points.Count + " stains in " + radius.ToString("0.#") + " m, " + watch.ElapsedMilliseconds + " ms" +
            (Points.Count > capacity ? "; only the newest " + capacity + " stay (Procedural Environment Blood Capacity)." : ".");
    });

    /// <summary>
    /// Removes all procedural stains and all EFT blood decals. Bullet holes stay: only EFT's two blood
    /// meshes are zeroed, which keeps its command buffers valid.
    /// </summary>
    internal static void ClearAll() => Run(() =>
    {
        bool procedural = EnvironmentBlood.ClearStains();
        int meshes = 0;
        DeferredDecalRenderer decals = Decals();
        if (decals != null)
        {
            Dictionary<Material, MeshData> byMaterial = Meshes(decals);
            if (ClearMesh(byMaterial, decals._environmentBlood)) meshes++;
            if (ClearMesh(byMaterial, decals._bleedingDecal)) meshes++;
        }
        return "Cleared " + (procedural ? "Rupture stains" : "no Rupture stains (renderer inactive)") + " and " + meshes + " EFT blood decal meshes.";
    });

    private static void Run(Func<string> action)
    {
        try { LastResult = action(); }
        catch (Exception exception)
        {
            LastResult = "Failed: " + exception.Message;
            RupturePlugin.Log.LogWarning("Blood stress test failed: " + exception);
        }
    }

    private static DeferredDecalRenderer Decals() =>
        Singleton<GameWorld>.Instantiated && Singleton<Effects>.Instantiated ? Singleton<Effects>.Instance.DeferredDecals : null;

    /// <summary>Fills <see cref="Points"/> and <see cref="Normals"/> with up to <paramref name="count"/> surface hits.</summary>
    private static bool Sample(int count, float radius, out string failure)
    {
        Points.Clear();
        Normals.Clear();
        Camera camera = CameraManager.Instance != null ? CameraManager.Instance.Camera : null;
        if (!Singleton<GameWorld>.Instantiated || camera == null)
        {
            failure = "Not in a raid.";
            return false;
        }
        Vector3 center = camera.transform.position;
        var random = new System.Random(Seed);
        int mask = BloodTracks.GroundMask;
        float reach = 2f * radius, radiusSquared = radius * radius;
        for (int attempt = 0, limit = count * AttemptsPerStain; attempt < limit && Points.Count < count; attempt++)
        {
            Vector3 origin = center + Direction(random) * (radius * (float)Math.Pow(random.NextDouble(), 1.0 / 3.0));
            if (!Physics.Raycast(origin, Direction(random), out RaycastHit hit, reach, mask, QueryTriggerInteraction.Ignore) ||
                (hit.point - center).sqrMagnitude > radiusSquared) continue;
            Points.Add(hit.point);
            Normals.Add(hit.normal);
        }
        failure = Points.Count == 0 ? "No world surfaces within " + radius.ToString("0.#") + " m." : null;
        return Points.Count != 0;
    }

    private static Vector3 Direction(System.Random random)
    {
        float z = 2f * (float)random.NextDouble() - 1f, angle = 2f * Mathf.PI * (float)random.NextDouble();
        float ring = Mathf.Sqrt(1f - z * z);
        return new Vector3(ring * Mathf.Cos(angle), z, ring * Mathf.Sin(angle));
    }

    private static bool ClearMesh(Dictionary<Material, MeshData> byMaterial, DeferredDecalRenderer.SingleDecal decal)
    {
        if (decal?.DecalMaterial == null || !byMaterial.TryGetValue(decal.DecalMaterial, out MeshData data)) return false;
        // All-zero projectors are degenerate and draw nothing; the mesh and buffers stay valid.
        Array.Clear(data.Vertices, 0, data.Vertices.Length);
        Array.Clear(data.Normals, 0, data.Normals.Length);
        Array.Clear(data.Tangents, 0, data.Tangents.Length);
        for (int index = 0; index < data.Uvs0.Count; index++) data.Uvs0[index] = data.Uvs1[index] = data.Uvs2[index] = Vector4.zero;
        data.UpdateInnerMesh();
        return true;
    }
}
