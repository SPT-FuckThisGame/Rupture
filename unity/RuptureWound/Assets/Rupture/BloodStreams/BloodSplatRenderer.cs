using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Rupture.Dismemberment.Classes.BloodStreams
{
/// <summary>
/// One environment blood stain as stored on the GPU. Layout matches <c>BloodSplat</c>
/// in <c>Rupture/ProceduralBlood</c> (64 bytes). The shader derives the whole look
/// from these fields, the stain's age and its seed; nothing is updated per frame.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct BloodSplat
{
    internal const uint KindSplat = 0;
    internal const uint KindPool = 1;
    internal const uint KindSpatter = 2;

    /// <summary>Hit point on the surface, world space.</summary>
    internal Vector3 Position;
    /// <summary>Impact radius for splats; final radius for pools (metres).</summary>
    internal float Radius;
    /// <summary>Surface normal at the hit.</summary>
    internal Vector3 Normal;
    /// <summary>Spawn time on the <see cref="BloodSplatRenderer.TimeId"/> clock (seconds).</summary>
    internal float SpawnTime;
    /// <summary>Travel direction of the impacting blood; projected onto the surface by the shader.</summary>
    internal Vector3 Flow;
    /// <summary>Relative amount of blood, 0..1. Drives thickness, crown, satellites and runs.</summary>
    internal float Volume;
    /// <summary>Per-stain random seed for shape, satellites and runs.</summary>
    internal uint Seed;
    /// <summary>
    /// <see cref="KindSplat"/> (drop or drip), <see cref="KindPool"/> (growing pool) or
    /// <see cref="KindSpatter"/> (high-velocity spray; <see cref="Radius"/> is the spray extent).
    /// </summary>
    internal uint Kind;
    /// <summary>Elongation of an impact splat, 1 / sin(impact angle); 1 for a perpendicular hit.</summary>
    internal float Stretch;
    /// <summary>Pool growth time constant (seconds); unused for splats.</summary>
    internal float Growth;
}

/// <summary>
/// Ring of <see cref="BloodSplat"/> records in a structured buffer, drawn with one
/// procedural indirect draw into the deferred G-buffer. The draw reads its instance
/// count from a GPU argument buffer, so a command buffer that recorded it once never
/// needs re-recording when stains are added. Adding or changing a record only marks
/// a dirty range, uploaded once by <see cref="Upload"/>.
/// </summary>
internal sealed class BloodSplatRenderer : IDisposable
{
    internal const string ShaderName = "Rupture/ProceduralBlood";
    internal const int Stride = 64;
    private const int VerticesPerSplat = 36;

    internal static readonly int TimeId = Shader.PropertyToID("_RuptureBloodTime");
    internal static readonly int DryTimeId = Shader.PropertyToID("_RuptureBloodDryTime");
    internal static readonly int CullDistanceId = Shader.PropertyToID("_RuptureBloodCullDistance");
    private static readonly int SplatsId = Shader.PropertyToID("_RuptureBloodSplats");

    private readonly BloodSplat[] _splats;
    private readonly uint[] _arguments = { VerticesPerSplat, 0, 0, 0 };
    private GraphicsBuffer _buffer;
    private GraphicsBuffer _argumentBuffer;
    private Material _material;
    private int _next;
    private int _dirtyStart = int.MaxValue;
    private int _dirtyEnd;
    private bool _countDirty = true;

    /// <summary>Creates the GPU buffers and the material for <paramref name="shader"/>.</summary>
    /// <exception cref="NotSupportedException">The shader or GPU cannot run the procedural draw.</exception>
    internal BloodSplatRenderer(Shader shader, int capacity)
    {
        if (shader == null) throw new ArgumentNullException(nameof(shader));
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (!shader.isSupported || SystemInfo.graphicsShaderLevel < 45 || !SystemInfo.supportsInstancing)
            throw new NotSupportedException(ShaderName + " is not supported on this GPU.");
        if (Marshal.SizeOf<BloodSplat>() != Stride) throw new InvalidOperationException("BloodSplat layout drifted from the shader.");
        _splats = new BloodSplat[capacity];
        try
        {
            _buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, Stride);
            _argumentBuffer = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments, _arguments.Length, sizeof(uint));
            _material = new Material(shader) { name = "Rupture procedural blood", hideFlags = HideFlags.HideAndDontSave };
            _material.SetBuffer(SplatsId, _buffer);
            _buffer.SetData(_splats);
            _argumentBuffer.SetData(_arguments);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal int Capacity => _splats.Length;
    internal int Count { get; private set; }
    /// <summary>
    /// Records added since creation or <see cref="Clear"/>. With <c>s</c> read right after an
    /// <see cref="Add"/>, its slot still holds that record while <c>TotalAdded - s &lt; Capacity</c>.
    /// </summary>
    internal long TotalAdded { get; private set; }
    internal Material Material => _material;

    /// <summary>Stores <paramref name="splat"/>, replacing the oldest record once the ring is full.</summary>
    /// <returns>The slot, usable with <see cref="Set"/> while the ring has not wrapped past it.</returns>
    internal int Add(in BloodSplat splat)
    {
        int index = _next;
        _splats[index] = splat;
        _next = (_next + 1) % _splats.Length;
        TotalAdded++;
        if (Count < _splats.Length)
        {
            Count++;
            _countDirty = true;
        }
        MarkDirty(index);
        return index;
    }

    /// <summary>Replaces the record in <paramref name="index"/>, e.g. to grow a pool.</summary>
    internal void Set(int index, in BloodSplat splat)
    {
        if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
        _splats[index] = splat;
        MarkDirty(index);
    }

    internal ref readonly BloodSplat Get(int index)
    {
        if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
        return ref _splats[index];
    }

    internal void Clear()
    {
        Count = 0;
        TotalAdded = 0;
        _next = 0;
        _countDirty = true;
        _dirtyStart = int.MaxValue;
        _dirtyEnd = 0;
    }

    /// <summary>Uploads the changed record range and the instance count. Call once per frame before rendering.</summary>
    internal void Upload()
    {
        if (_buffer == null) return;
        if (_dirtyStart < _dirtyEnd)
        {
            _buffer.SetData(_splats, _dirtyStart, _dirtyStart, _dirtyEnd - _dirtyStart);
            _dirtyStart = int.MaxValue;
            _dirtyEnd = 0;
        }
        if (_countDirty)
        {
            _arguments[1] = (uint)Count;
            _argumentBuffer.SetData(_arguments);
            _countDirty = false;
        }
    }

    /// <summary>
    /// Records the draw. The caller has bound GBuffer0-2 and RT3 (CameraTarget with HDR,
    /// GBuffer3 otherwise) with the camera depth, and a copy of GBuffer2 as <c>_NormalsCopy</c>,
    /// as EFT's static decal buffer does.
    /// </summary>
    internal void AppendDraw(CommandBuffer buffer)
    {
        buffer.DrawProceduralIndirect(Matrix4x4.identity, _material, 0, MeshTopology.Triangles, _argumentBuffer, 0);
    }

    public void Dispose()
    {
        _buffer?.Release();
        _argumentBuffer?.Release();
        _buffer = null;
        _argumentBuffer = null;
        if (_material != null)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(_material);
            else UnityEngine.Object.DestroyImmediate(_material);
            _material = null;
        }
    }

    private void MarkDirty(int index)
    {
        if (index < _dirtyStart) _dirtyStart = index;
        if (index + 1 > _dirtyEnd) _dirtyEnd = index + 1;
    }
}
}
