using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Rupture.Dismemberment.Classes.BloodStreams;

namespace Rupture.Clothing
{
    /// <summary>What the loaded mesh is known to be, to find it again among the meshes of its bundle.</summary>
    internal sealed class BundleMeshRequest
    {
        /// <summary>The item's own bundle first, then its dependencies.</summary>
        internal ClothingBundleSource[] Bundles;
        internal string Name;
        internal int VertexCount;
        internal int[] IndexCounts;
        /// <summary>Center and half size of the mesh's bounds, x y z each.</summary>
        internal float[] Bounds;
    }

    /// <summary>
    /// Reads the geometry of one mesh from its bundle file, without loading or changing anything in the game. EFT 5.0 marks all
    /// gear meshes unreadable, and its engine offers no way to copy them back from the GPU. Uses no Unity types; any thread.
    /// </summary>
    internal static class BundleMeshReader
    {
        private const int StreamAlignment = 16;
        private const float BoundsTolerance = 1e-3f;

        /// <exception cref="InvalidDataException">No bundle has the mesh, or its data is not usable.</exception>
        internal static BodyWoundMeshSource Read(BundleMeshRequest request)
        {
            var manager = new AssetsManager();
            try
            {
                var objects = new ClothingObjectReader(manager);
                foreach (ClothingBundleSource source in request.Bundles)
                {
                    BundleFileInstance bundle = ClothingBundlePlan.LoadUnpacked(manager, source.Path);
                    for (int index = 0; index < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; index++)
                    {
                        // UnityFS directory flag 4 denotes a serialized asset file.
                        if ((bundle.file.BlockAndDirInfo.DirectoryInfos[index].Flags & 4) == 0) continue;
                        AssetsFileInstance file = manager.LoadAssetsFileFromBundle(bundle, index, false);
                        foreach (AssetFileInfo info in file.file.GetAssetsOfType(AssetClassID.Mesh))
                        {
                            if (objects.ReadName(file, info) != request.Name) continue;
                            AssetTypeValueField mesh = objects.Read(file, info);
                            if (Matches(mesh, request)) return Convert(mesh, bundle);
                        }
                    }
                }
                throw new InvalidDataException("the mesh is in none of the item's " + request.Bundles.Length + " bundles");
            }
            finally { manager.UnloadAll(true); }
        }

        /// <summary>Several meshes of one bundle may share a name, but not their size and bounds unless they are copies.</summary>
        private static bool Matches(AssetTypeValueField mesh, BundleMeshRequest request)
        {
            List<AssetTypeValueField> submeshes = mesh["m_SubMeshes"]["Array"].Children;
            if (mesh["m_VertexData"]["m_VertexCount"].AsLong != request.VertexCount || submeshes.Count != request.IndexCounts.Length) return false;
            for (int i = 0; i < submeshes.Count; i++)
                if (submeshes[i]["indexCount"].AsLong != request.IndexCounts[i]) return false;
            AssetTypeValueField center = mesh["m_LocalAABB"]["m_Center"], extent = mesh["m_LocalAABB"]["m_Extent"];
            return IsNear(center["x"], request.Bounds[0]) && IsNear(center["y"], request.Bounds[1]) && IsNear(center["z"], request.Bounds[2]) &&
                IsNear(extent["x"], request.Bounds[3]) && IsNear(extent["y"], request.Bounds[4]) && IsNear(extent["z"], request.Bounds[5]);
        }

        private static bool IsNear(AssetTypeValueField value, float expected) => Math.Abs(value.AsFloat - expected) < BoundsTolerance;

        private static BodyWoundMeshSource Convert(AssetTypeValueField mesh, BundleFileInstance bundle)
        {
            if (mesh["m_MeshCompression"].AsInt != 0) throw new InvalidDataException("the mesh is stored compressed");
            int indexStride = mesh["m_IndexFormat"].AsInt == 0 ? 2 : 4;
            AssetTypeValueField data = mesh["m_VertexData"];
            var channels = data["m_Channels"]["Array"].Children.Select(channel => new BodyWoundMeshSource.Channel
            {
                Stream = channel["stream"].AsInt, Offset = channel["offset"].AsInt, Format = channel["format"].AsInt,
                // The upper bits flag instance data.
                Dimension = channel["dimension"].AsInt & 15
            }).ToArray();
            var result = new BodyWoundMeshSource
            {
                VertexCount = data["m_VertexCount"].AsInt, IndexStride = indexStride, Indices = mesh["m_IndexBuffer"]["Array"].AsByteArray,
                Vertices = ReadVertices(mesh, bundle),
                Submeshes = mesh["m_SubMeshes"]["Array"].Children.Select(submesh => new BodyWoundMeshSource.Submesh
                {
                    Start = checked((int)(submesh["firstByte"].AsLong / indexStride)), Count = submesh["indexCount"].AsInt, BaseVertex = submesh["baseVertex"].AsInt
                }).ToArray(),
                // Unity's VertexAttribute values: Position, Normal, BlendWeight, BlendIndices.
                Position = channels.ElementAtOrDefault(0), Normal = channels.ElementAtOrDefault(1),
                Weight = channels.ElementAtOrDefault(12), Bone = channels.ElementAtOrDefault(13)
            };
            int streams = channels.Max(channel => channel.Stream) + 1;
            result.StreamStart = new int[streams];
            result.StreamStride = new int[streams];
            foreach (BodyWoundMeshSource.Channel channel in channels)
            {
                int size = BodyWoundMeshSource.ComponentSize(channel.Format) * channel.Dimension;
                if (channel.Dimension > 0 && size == 0) throw new InvalidDataException("unknown vertex format " + channel.Format);
                result.StreamStride[channel.Stream] += size;
            }
            for (int stream = 1; stream < streams; stream++)
                result.StreamStart[stream] = checked(result.StreamStart[stream - 1] + result.StreamStride[stream - 1] * result.VertexCount + StreamAlignment - 1) & -StreamAlignment;
            string problem = result.FindProblem(mesh["m_BindPose"]["Array"].Children.Count > 0);
            if (problem != null) throw new InvalidDataException(problem);
            return result;
        }

        /// <summary>Large meshes keep their vertices in a second file of the bundle.</summary>
        private static byte[] ReadVertices(AssetTypeValueField mesh, BundleFileInstance bundle)
        {
            AssetTypeValueField stream = mesh["m_StreamData"];
            int size = stream.IsDummy ? 0 : stream["size"].AsInt;
            if (size == 0) return mesh["m_VertexData"]["m_DataSize"].AsByteArray;
            string path = stream["path"].AsString;
            int index = bundle.file.GetFileIndex(path.Substring(path.LastIndexOf('/') + 1));
            if (index < 0) throw new InvalidDataException("the mesh's data file is not in its bundle");
            bundle.file.GetFileRange(index, out long start, out long length);
            long offset = stream["offset"].AsLong;
            if (offset < 0 || offset + size > length) throw new InvalidDataException("the mesh's data lies outside its file");
            AssetsFileReader reader = bundle.file.DataReader;
            reader.Position = start + offset;
            byte[] vertices = reader.ReadBytes(size);
            return vertices.Length == size ? vertices : throw new EndOfStreamException("the mesh's data file ended early");
        }
    }
}
