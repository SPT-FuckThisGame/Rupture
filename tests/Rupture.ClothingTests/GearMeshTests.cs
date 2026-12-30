using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Rupture.Clothing;
using Rupture.Dismemberment.Classes.BloodStreams;

/// <summary>Wounds on gear need the geometry of meshes the game keeps unreadable; every worn item must give its up.</summary>
internal static class GearMeshTests
{
    private const string Equipment = "assets/content/items/equipment/";
    private static readonly string[] Worn = { "rig", "vest", "armor", "backpack", "helmet" };

    internal static void Run(Dictionary<string, ClothingBundleSource> sources)
    {
        var failures = new List<string>();
        int items = 0, meshes = 0;
        double worst = 0, total = 0;
        foreach (ClothingBundleSource item in sources.Values.Where(source => source.Key.StartsWith(Equipment, StringComparison.OrdinalIgnoreCase) &&
            Worn.Any(word => source.Key.Contains(word, StringComparison.OrdinalIgnoreCase)) && File.Exists(source.Path)).ToArray())
        {
            List<BundleMeshRequest> requests;
            try { requests = FindRequests(item, sources); }
            catch (Exception exception) { failures.Add(item.Key + ": " + exception.Message); continue; }
            if (requests.Count > 0) items++;
            foreach (BundleMeshRequest request in requests)
            {
                meshes++;
                long started = Stopwatch.GetTimestamp();
                try
                {
                    BodyWoundMeshSource mesh = BundleMeshReader.Read(request);
                    double milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    worst = Math.Max(worst, milliseconds);
                    total += milliseconds;
                    string problem = Verify(mesh, request);
                    if (problem != null) failures.Add(item.Key + " " + request.Name + ": " + problem);
                }
                catch (Exception exception) { failures.Add(item.Key + " " + request.Name + ": " + exception.Message); }
            }
        }
        Console.WriteLine($"Gear: items={items}, meshes={meshes}, failures={failures.Count}, readMeanMs={total / Math.Max(1, meshes):F1}, readWorstMs={worst:F1}");
        foreach (string failure in failures.Take(20)) Console.WriteLine("FAIL: " + failure);
        if (meshes == 0 || failures.Count > 0) throw new Exception("gear meshes could not be read");
        Console.WriteLine("PASS: every gear mesh is read from its item's bundles");
    }

    /// <summary>What the game would ask for: every mesh a renderer of the item uses, by the values the loaded mesh shows.</summary>
    private static List<BundleMeshRequest> FindRequests(ClothingBundleSource item, Dictionary<string, ClothingBundleSource> sources)
    {
        var bundles = new List<ClothingBundleSource>();
        void Add(string key)
        {
            if (!sources.TryGetValue(key, out ClothingBundleSource source) || bundles.Contains(source)) return;
            bundles.Add(source);
            foreach (string dependency in source.Dependencies) Add(dependency);
        }
        Add(item.Key);
        var manager = new AssetsManager();
        try
        {
            var objects = new ClothingObjectReader(manager);
            var files = new Dictionary<string, AssetsFileInstance>(StringComparer.OrdinalIgnoreCase);
            AssetsFileInstance Open(string name)
            {
                if (files.TryGetValue(name, out AssetsFileInstance known)) return known;
                foreach (ClothingBundleSource source in bundles)
                {
                    BundleFileInstance bundle = ClothingBundlePlan.LoadUnpacked(manager, source.Path);
                    int index = bundle.file.GetFileIndex(name);
                    if (index >= 0) return files[name] = manager.LoadAssetsFileFromBundle(bundle, index, false);
                }
                return files[name] = null;
            }
            BundleFileInstance own = ClothingBundlePlan.LoadUnpacked(manager, item.Path);
            var requests = new Dictionary<string, BundleMeshRequest>();
            foreach (AssetBundleDirectoryInfo entry in own.file.BlockAndDirInfo.DirectoryInfos.Where(entry => (entry.Flags & 4) != 0).ToArray())
            {
                AssetsFileInstance file = Open(entry.Name);
                foreach (AssetFileInfo info in file.file.GetAssetsOfType(AssetClassID.MeshFilter).Concat(file.file.GetAssetsOfType(AssetClassID.SkinnedMeshRenderer)))
                {
                    AssetTypeValueField pointer = objects.Read(file, info)["m_Mesh"];
                    long id = pointer["m_PathID"].AsLong;
                    int external = pointer["m_FileID"].AsInt;
                    if (id == 0) continue;
                    AssetsFileInstance owner = external == 0 ? file : Open(Path.GetFileName(file.file.Metadata.Externals[external - 1].PathName));
                    AssetFileInfo target = owner?.file.GetAssetInfo(id);
                    // Unity's built-in cubes and the like.
                    if (target == null || requests.ContainsKey(owner.name + id)) continue;
                    AssetTypeValueField mesh = objects.Read(owner, target);
                    AssetTypeValueField center = mesh["m_LocalAABB"]["m_Center"], extent = mesh["m_LocalAABB"]["m_Extent"];
                    requests[owner.name + id] = new BundleMeshRequest
                    {
                        Bundles = bundles.ToArray(), Name = mesh["m_Name"].AsString, VertexCount = mesh["m_VertexData"]["m_VertexCount"].AsInt,
                        IndexCounts = mesh["m_SubMeshes"]["Array"].Children.Select(submesh => submesh["indexCount"].AsInt).ToArray(),
                        Bounds = new[] { center, extent }.SelectMany(value => new[] { value["x"].AsFloat, value["y"].AsFloat, value["z"].AsFloat }).ToArray()
                    };
                }
            }
            return requests.Values.ToList();
        }
        finally { manager.UnloadAll(true); }
    }

    private static string Verify(BodyWoundMeshSource mesh, BundleMeshRequest request)
    {
        int[] triangles = mesh.ReadTriangles(out _);
        if (triangles.Length != request.IndexCounts.Sum()) return "wrong number of indices";
        int badNormals = 0;
        for (int vertex = 0; vertex < mesh.VertexCount; vertex++)
        {
            float length = 0f;
            for (int axis = 0; axis < 3; axis++)
            {
                float value = mesh.ReadReal(mesh.Position, vertex, axis), normal = mesh.ReadReal(mesh.Normal, vertex, axis);
                length += normal * normal;
                if (Math.Abs(value - request.Bounds[axis]) > request.Bounds[axis + 3] + 0.01f && mesh.Weight.Dimension == 0) return "a vertex lies outside the mesh's bounds";
            }
            if (Math.Abs(length - 1f) > 0.02f) badNormals++;
            float weight = mesh.Weight.Dimension == 0 ? 1f : 0f;
            for (int i = 0; i < mesh.Weight.Dimension; i++) weight += mesh.ReadReal(mesh.Weight, vertex, i);
            if (Math.Abs(weight - 1f) > 0.01f) return "the bone weights of a vertex do not add up to 1";
        }
        return badNormals > mesh.VertexCount / 100 ? badNormals + " normals are not unit length" : null;
    }
}
