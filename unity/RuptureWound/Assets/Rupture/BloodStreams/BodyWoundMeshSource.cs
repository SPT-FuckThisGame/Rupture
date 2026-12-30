using System;

namespace Rupture.Dismemberment.Classes.BloodStreams
{
/// <summary>
/// The raw vertex and index data of one mesh, as Unity stores it, for meshes the game does not let anyone read.
/// <see cref="BodyWoundMesh"/> can be built from it on any thread. Uses no Unity types.
/// </summary>
internal sealed class BodyWoundMeshSource
{
    /// <summary>One vertex attribute. <see cref="Format"/> has the values of Unity's VertexAttributeFormat.</summary>
    internal struct Channel
    {
        internal int Stream;
        internal int Offset;
        internal int Dimension;
        internal int Format;
    }

    internal struct Submesh
    {
        internal int Start;
        internal int Count;
        internal int BaseVertex;
    }

    private const int Float32 = 0, Float16 = 1, UNorm8 = 2, SNorm8 = 3, UNorm16 = 4, SNorm16 = 5, UInt8 = 6, UInt16 = 8, UInt32 = 10;

    internal int VertexCount;
    internal Submesh[] Submeshes;
    /// <summary>All vertex streams; a stream begins at its entry in <see cref="StreamStart"/>.</summary>
    internal byte[] Vertices;
    internal int[] StreamStart;
    internal int[] StreamStride;
    internal byte[] Indices;
    /// <summary>Bytes per index, 2 or 4.</summary>
    internal int IndexStride;
    internal Channel Position;
    internal Channel Normal;
    internal Channel Weight;
    internal Channel Bone;

    /// <summary>Bytes per component of a vertex format; 0 for an unknown one.</summary>
    internal static int ComponentSize(int format) => format < 0 ? 0 : format < 1 ? 4 : format < 2 ? 2 : format < 4 ? 1 : format < 6 ? 2 : format < 8 ? 1 : format < 10 ? 2 : format < 12 ? 4 : 0;

    /// <summary>Why no wounds can be placed on the mesh; null when they can.</summary>
    internal string FindProblem(bool isSkinned)
    {
        if (!IsReal(Position) || !IsReal(Normal)) return "positions or normals have an unknown format";
        if (isSkinned && (!IsReal(Weight, 1) || (Bone.Format != UInt8 && Bone.Format != UInt16 && Bone.Format != UInt32) || Bone.Dimension < Weight.Dimension))
            return "bone weights have an unknown format";
        foreach (Channel channel in isSkinned ? new[] { Position, Normal, Weight, Bone } : new[] { Position, Normal })
            if (StreamStart[channel.Stream] + (long)StreamStride[channel.Stream] * VertexCount > Vertices.Length) return "the vertex data is cut short";
        foreach (Submesh submesh in Submeshes)
            if (((long)submesh.Start + submesh.Count) * IndexStride > Indices.Length) return "the index data is cut short";
        return null;
    }

    private static bool IsReal(in Channel channel, int dimension = 3) => channel.Dimension >= dimension && channel.Format >= Float32 && channel.Format <= SNorm16;

    /// <summary>All submeshes back to back.</summary>
    internal int[] ReadTriangles(out int[] submeshTriangleBase)
    {
        submeshTriangleBase = new int[Submeshes.Length];
        int total = 0;
        for (int i = 0; i < Submeshes.Length; i++)
        {
            submeshTriangleBase[i] = total / 3;
            total += Submeshes[i].Count;
        }
        var triangles = new int[total];
        int written = 0;
        foreach (Submesh submesh in Submeshes)
            for (int i = 0; i < submesh.Count; i++)
            {
                int index = submesh.Start + i;
                int vertex = submesh.BaseVertex + (IndexStride == 4 ? BitConverter.ToInt32(Indices, index * 4) : BitConverter.ToUInt16(Indices, index * 2));
                if ((uint)vertex >= (uint)VertexCount) throw new InvalidOperationException("index " + vertex + " is outside the mesh's " + VertexCount + " vertices");
                triangles[written++] = vertex;
            }
        return triangles;
    }

    internal float ReadReal(in Channel channel, int vertex, int component)
    {
        int at = StreamStart[channel.Stream] + vertex * StreamStride[channel.Stream] + channel.Offset;
        switch (channel.Format)
        {
            case Float32: return BitConverter.ToSingle(Vertices, at + component * 4);
            case Float16: return HalfToSingle(BitConverter.ToUInt16(Vertices, at + component * 2));
            case SNorm16: return Math.Max(BitConverter.ToInt16(Vertices, at + component * 2) / 32767f, -1f);
            case UNorm16: return BitConverter.ToUInt16(Vertices, at + component * 2) / 65535f;
            case SNorm8: return Math.Max((sbyte)Vertices[at + component] / 127f, -1f);
            case UNorm8: return Vertices[at + component] / 255f;
            default: throw new InvalidOperationException("vertex format " + channel.Format + " is not a real number");
        }
    }

    internal int ReadBone(int vertex, int component)
    {
        int at = StreamStart[Bone.Stream] + vertex * StreamStride[Bone.Stream] + Bone.Offset;
        switch (Bone.Format)
        {
            case UInt8: return Vertices[at + component];
            case UInt16: return BitConverter.ToUInt16(Vertices, at + component * 2);
            default: return checked((int)BitConverter.ToUInt32(Vertices, at + component * 4));
        }
    }

    private static float HalfToSingle(ushort half)
    {
        int exponent = (half >> 10) & 31, mantissa = half & 1023;
        float value = exponent == 0 ? mantissa * (1f / 16777216f)
            : BitConverter.Int32BitsToSingle(((exponent == 31 ? 255 : exponent + 112) << 23) | (mantissa << 13));
        return (half & 0x8000) != 0 ? -value : value;
    }
}
}
