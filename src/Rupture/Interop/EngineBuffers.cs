using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Rupture.Interop;

/// <summary>Unity's mesh and buffer calls for managed lists and arrays, without an IL2CPP allocation per call. Main thread only.</summary>
internal static unsafe class EngineBuffers
{
    internal static void SetVertices(this Mesh mesh, List<Vector3> values) =>
        mesh.SetVertices(EngineArray<Vector3>.Fill(CollectionsMarshal.AsSpan(values)), 0, values.Count);

    internal static void GetVertices(this Mesh mesh, List<Vector3> values)
    {
        mesh.GetVertices(EngineArray<Vector3>.List);
        EngineArray<Vector3>.CopyTo(values);
    }

    internal static void SetNormals(this Mesh mesh, List<Vector3> values) =>
        mesh.SetNormals(EngineArray<Vector3>.Fill(CollectionsMarshal.AsSpan(values)), 0, values.Count);

    internal static void GetNormals(this Mesh mesh, List<Vector3> values)
    {
        mesh.GetNormals(EngineArray<Vector3>.List);
        EngineArray<Vector3>.CopyTo(values);
    }

    internal static void SetTangents(this Mesh mesh, List<Vector4> values) =>
        mesh.SetTangents(EngineArray<Vector4>.Fill(CollectionsMarshal.AsSpan(values)), 0, values.Count);

    internal static void GetTangents(this Mesh mesh, List<Vector4> values)
    {
        mesh.GetTangents(EngineArray<Vector4>.List);
        EngineArray<Vector4>.CopyTo(values);
    }

    internal static void SetColors(this Mesh mesh, List<Color> values) =>
        mesh.SetColors(EngineArray<Color>.Fill(CollectionsMarshal.AsSpan(values)), 0, values.Count);

    internal static void GetColors(this Mesh mesh, List<Color> values)
    {
        mesh.GetColors(EngineArray<Color>.List);
        EngineArray<Color>.CopyTo(values);
    }

    internal static void SetColors(this Mesh mesh, List<Color32> values) =>
        mesh.SetColors(EngineArray<Color32>.Fill(CollectionsMarshal.AsSpan(values)), 0, values.Count);

    internal static void GetColors(this Mesh mesh, List<Color32> values)
    {
        mesh.GetColors(EngineArray<Color32>.List);
        EngineArray<Color32>.CopyTo(values);
    }

    internal static void SetUVs(this Mesh mesh, int channel, List<Vector2> values) =>
        mesh.SetUVs(channel, EngineArray<Vector2>.Fill(CollectionsMarshal.AsSpan(values)), 0, values.Count);

    internal static void GetUVs(this Mesh mesh, int channel, List<Vector2> values)
    {
        mesh.GetUVs(channel, EngineArray<Vector2>.List);
        EngineArray<Vector2>.CopyTo(values);
    }

    internal static void SetUVs(this Mesh mesh, int channel, List<Vector3> values) =>
        mesh.SetUVs(channel, EngineArray<Vector3>.Fill(CollectionsMarshal.AsSpan(values)), 0, values.Count);

    internal static void GetUVs(this Mesh mesh, int channel, List<Vector3> values)
    {
        mesh.GetUVs(channel, EngineArray<Vector3>.List);
        EngineArray<Vector3>.CopyTo(values);
    }

    internal static void SetUVs(this Mesh mesh, int channel, List<Vector4> values) =>
        mesh.SetUVs(channel, EngineArray<Vector4>.Fill(CollectionsMarshal.AsSpan(values)), 0, values.Count);

    internal static void GetUVs(this Mesh mesh, int channel, List<Vector4> values)
    {
        mesh.GetUVs(channel, EngineArray<Vector4>.List);
        EngineArray<Vector4>.CopyTo(values);
    }

    internal static void SetTriangles(this Mesh mesh, List<int> triangles, int submesh, bool calculateBounds = true) =>
        mesh.SetTriangles(EngineArray<int>.Fill(CollectionsMarshal.AsSpan(triangles)), 0, triangles.Count, submesh, calculateBounds, 0);

    internal static void GetTriangles(this Mesh mesh, List<int> triangles, int submesh, bool applyBaseVertex = true)
    {
        mesh.GetTriangles(EngineArray<int>.List, submesh, applyBaseVertex);
        EngineArray<int>.CopyTo(triangles);
    }

    internal static void SetData<T>(this ComputeBuffer buffer, T[] data) where T : unmanaged => buffer.SetData(data, 0, 0, data.Length);

    internal static void SetData<T>(this ComputeBuffer buffer, T[] data, int start, int bufferStart, int count) where T : unmanaged
    {
        CheckRange(data.Length, start, count);
        fixed (T* source = data) buffer.InternalSetNativeData((IntPtr)source, start, bufferStart, count, sizeof(T));
    }

    internal static void SetData<T>(this GraphicsBuffer buffer, T[] data) where T : unmanaged => buffer.SetData(data, 0, 0, data.Length);

    internal static void SetData<T>(this GraphicsBuffer buffer, T[] data, int start, int bufferStart, int count) where T : unmanaged
    {
        CheckRange(data.Length, start, count);
        fixed (T* source = data) buffer.InternalSetNativeData((IntPtr)source, start, bufferStart, count, sizeof(T));
    }

    /// <summary>The engine reads the memory it is given without checking it.</summary>
    private static void CheckRange(int length, int start, int count)
    {
        if (start < 0 || count < 0 || start > length - count)
            throw new ArgumentOutOfRangeException(nameof(count), $"Range {start}+{count} is outside the {length} elements.");
    }
}
