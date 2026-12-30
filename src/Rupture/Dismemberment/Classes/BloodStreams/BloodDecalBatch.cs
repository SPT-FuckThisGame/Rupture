using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using DeferredDecals;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using UnityEngine.Rendering;
using Work = Rupture.Ragdolls.Classes.ShadowRagdollWorld.MainThreadWork;
using MeshData = DeferredDecals.DeferredDecalRenderer.ManagedMesh;
using AttributeList = Il2CppSystem.Collections.Generic.List<UnityEngine.Rendering.VertexAttributeDescriptor>;

namespace Rupture.Dismemberment.Classes.BloodStreams;

// Keep native projector generation and ring insertion intact; replace only the
// whole-mesh upload at the end of AddCubeToMesh. Inside our synchronous emission scope uploads coalesce until
// scope exit; outside it (vanilla impact marks) the single projector uploads at
// once. Either way only dirty ranges reach the mesh. Constructors still upload.
internal static class BloodDecalBatch
{
    private static HookSet _hooks;
    /// <summary>First vertex of the projector being written, or -1 outside AddCubeToMesh.</summary>
    private static int _projectorStart = -1;
    private static int _depth;
    private const int ProjectorVertices = 24, MaximumRanges = 32, MaximumPartialVertices = 768, VertexStride = 88;
    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex { internal Vector3 Position, Normal; internal Vector4 Tangent, Uv0, Uv1, Uv2; }
    private struct Range { internal int Start, End; }
    private sealed class Pending
    {
        internal MeshData Data;
        internal readonly Range[] Ranges = new Range[MaximumRanges];
        internal int Count;
        internal bool Full;
        internal void Add(int start)
        {
            if (Full) return;
            if (start < 0 || start % ProjectorVertices != 0 || start > Data.Vertices.Length - ProjectorVertices)
            { Full = true; return; }
            int end = start + ProjectorVertices, first = 0;
            while (first < Count && Ranges[first].End < start) first++;
            int last = first;
            while (last < Count && Ranges[last].Start <= end)
            { start = Math.Min(start, Ranges[last].Start); end = Math.Max(end, Ranges[last].End); last++; }
            int removed = last - first;
            if (removed == 0 && Count == MaximumRanges) { Full = true; return; }
            Array.Copy(Ranges, last, Ranges, first + 1, Count - last);
            Ranges[first] = new Range { Start = start, End = end };
            Count += 1 - removed;
        }
    }
    // Reuse only bounded scratch/range storage, never retain a native mesh between calls.
    private static readonly List<Pending> PendingMeshes = new List<Pending>(4);
    private static readonly Pending Immediate = new Pending();
    private static readonly Vertex[] Scratch = new Vertex[MaximumPartialVertices];
    private static AttributeList _attributes;
    private static int _pendingCount;
    private static bool _partialFailed;
    internal static void Install() => _hooks = HookSet.TryStart("Blood decal batching", "native uploads are retained.",
        () => new ModulePatch[] { new ProjectorPatch(), new UploadPatch() });

    /// <summary>Notes which vertices the projector goes to: the upload itself is not told.</summary>
    internal sealed class ProjectorPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("BloodDecalProjectorPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(DeferredDecalRenderer), nameof(DeferredDecalRenderer.AddCubeToMesh),
            typeof(Vector3), typeof(Vector3), typeof(MeshData), typeof(DeferredDecalRenderer.SingleDecal), typeof(float));

        [PatchPrefix]
        private static void Prefix(DeferredDecalRenderer __instance)
        {
            Probe.Hit();
            try { _projectorStart = __instance._currentDecalIndex * ProjectorVertices; }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchFinalizer]
        private static void Finalizer() => _projectorStart = -1;
    }

    internal sealed class UploadPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("BloodDecalUploadPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(MeshData), nameof(MeshData.UpdateInnerMesh));

        [PatchPrefix]
        private static bool Prefix(MeshData __instance)
        {
            Probe.Hit();
            int start = _projectorStart;
            if (start < 0) return true;
            // Cleared first: a full upload below calls the patched method again.
            _projectorStart = -1;
            try
            {
                Upload(__instance, start);
                return false;
            }
            catch (Exception exception)
            {
                Probe.Fail(exception);
                return true;
            }
        }
    }

    private static void Upload(MeshData data, int startvIndex)
    {
        if (_depth == 0)
        {
            // Native emissions (bullet impacts on static geometry) share these meshes. Their cost
            // must not scale with capacity, but they stay out of Rupture's blood trace counters.
            Immediate.Data = data; Immediate.Count = 0; Immediate.Full = false; Immediate.Add(startvIndex);
            try { Flush(Immediate, false); }
            finally { Immediate.Data = null; }
            return;
        }
        ShadowRagdollWorld.RecordMainThreadWork(Work.BloodDecalDeferredUploads, 1);
        for (int i = 0; i < _pendingCount; i++)
            if (PendingMeshes[i].Data.Pointer == data.Pointer) { PendingMeshes[i].Add(startvIndex); return; }
        if (_pendingCount == PendingMeshes.Count) PendingMeshes.Add(new Pending());
        Pending pending = PendingMeshes[_pendingCount++];
        pending.Data = data; pending.Count = 0; pending.Full = false; pending.Add(startvIndex);
    }
    private static bool Compatible(MeshData data)
    {
        Mesh mesh = data.Mesh;
        int count = data.Vertices.Length;
        if (!mesh.isReadable || mesh.vertexCount != count || mesh.vertexBufferCount != 1 ||
            data.Normals.Length != count || data.Tangents.Length != count ||
            data.Uvs0.Count != count || data.Uvs1.Count != count || data.Uvs2.Count != count ||
            mesh.GetVertexBufferStride(0) != VertexStride) return false;
        AttributeList attributes = _attributes ??= new AttributeList(6);
        attributes.Clear(); mesh.GetVertexAttributes(attributes);
        if (attributes.Count != 6) return false;
        int offset = 0;
        for (int i = 0; i < attributes.Count; i++)
        {
            VertexAttribute expected = i == 0 ? VertexAttribute.Position : i == 1 ? VertexAttribute.Normal :
                i == 2 ? VertexAttribute.Tangent : (VertexAttribute)((int)VertexAttribute.TexCoord0 + i - 3);
            var attribute = attributes[i]; int dimension = i < 2 ? 3 : 4;
            if (attribute.attribute != expected || attribute.format != VertexAttributeFormat.Float32 ||
                attribute.dimension != dimension || attribute.stream != 0 || mesh.GetVertexAttributeOffset(expected) != offset) return false;
            offset += dimension * sizeof(float);
        }
        return true;
    }
    private static void Flush(Pending pending, bool trace)
    {
        MeshData data = pending.Data;
        int vertices = 0;
        for (int i = 0; i < pending.Count; i++) vertices += pending.Ranges[i].End - pending.Ranges[i].Start;
        bool partial = !pending.Full && !_partialFailed && vertices <= MaximumPartialVertices && vertices <= data.Vertices.Length / 4;
        if (partial)
        {
            try
            {
                partial = Compatible(data);
                if (!partial) { if (trace) ShadowRagdollWorld.RecordMainThreadWork(Work.BloodDecalLayoutFallbacks, 1); }
                else
                {
                    Bounds bounds = data.Mesh.bounds;
                    // Views of the engine arrays; reading the lists element by element would box every value.
                    Span<Vector3> positions = data.Vertices.AsSpan(), normals = data.Normals.AsSpan();
                    Span<Vector4> tangents = data.Tangents.AsSpan(), uv0 = Items(data.Uvs0), uv1 = Items(data.Uvs1), uv2 = Items(data.Uvs2);
                    for (int range = 0; range < pending.Count; range++)
                    {
                        Range dirty = pending.Ranges[range]; int count = dirty.End - dirty.Start;
                        for (int j = 0; j < count; j++)
                        {
                            int index = dirty.Start + j;
                            Scratch[j] = new Vertex { Position = positions[index], Normal = normals[index],
                                Tangent = tangents[index], Uv0 = uv0[index], Uv1 = uv1[index], Uv2 = uv2[index] };
                            bounds.Encapsulate(positions[index]);
                        }
                        Write(data.Mesh, dirty.Start, count);
                        if (trace) { ShadowRagdollWorld.RecordMainThreadWork(Work.BloodDecalUploadRanges, 1); RecordVolume(count); }
                    }
                    data.Mesh.bounds = bounds;
                }
            }
            catch (Exception exception)
            {
                // Repair any partial writes from authoritative native arrays, and stop retrying
                // an unsupported upload path for this plugin lifetime.
                partial = false; _partialFailed = true;
                RupturePlugin.Log.LogWarning("Partial decal uploads unavailable; native uploads retained: " + exception.Message);
            }
        }
        if (!partial)
        {
            data.UpdateInnerMesh();
            if (trace) { RecordVolume(data.Vertices.Length); ShadowRagdollWorld.RecordMainThreadWork(Work.BloodDecalFullUploads, 1); }
        }
        else if (trace) ShadowRagdollWorld.RecordMainThreadWork(Work.BloodDecalPartialUploads, 1);
        if (trace) ShadowRagdollWorld.RecordMainThreadWork(Work.BloodDecalUploads, 1);
    }
    private static Span<Vector4> Items(Il2CppSystem.Collections.Generic.List<Vector4> list) =>
        list._items.Cast<Il2CppStructArray<Vector4>>().AsSpan().Slice(0, list.Count);

    private static unsafe void Write(Mesh mesh, int start, int count)
    {
        fixed (Vertex* source = Scratch)
            mesh.InternalSetVertexBufferData(0, (IntPtr)source, 0, start, count, sizeof(Vertex), MeshUpdateFlags.DontRecalculateBounds);
    }

    private static void RecordVolume(int vertices)
    {
        ShadowRagdollWorld.RecordMainThreadWork(Work.BloodDecalUploadVertices, vertices);
        ShadowRagdollWorld.RecordMainThreadWork(Work.BloodDecalUploadBytes, (long)vertices * VertexStride);
    }
    internal static Scope Begin() { _depth++; return new Scope(); }
    internal readonly struct Scope : IDisposable
    {
        public void Dispose()
        {
            if (--_depth != 0) return;
            try
            {
                using (ShadowRagdollWorld.TraceMainThread(ShadowRagdollWorld.MainThreadStage.BloodDecalUpload))
                    for (int i = 0; i < _pendingCount; i++) Flush(PendingMeshes[i], true);
            }
            finally { ClearPending(); }
        }
    }
    private static void ClearPending()
    {
        for (int i = 0; i < _pendingCount; i++) PendingMeshes[i].Data = null;
        _pendingCount = 0;
    }
    internal static void Shutdown() { _hooks?.Stop(); _hooks = null; ClearPending(); Immediate.Data = null; _depth = 0; _partialFailed = false; _projectorStart = -1; }
}
