using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Rupture.Dismemberment.Classes.BloodStreams
{
/// <summary>What a bullet did to the surface; picks the shapes and how much blood they carry.</summary>
internal enum BodyWoundKind : uint
{
    Entry = 0,
    Exit = 1,
    ThroughArmor = 2,
    Absorbed = 3,
    Graze = 4,
    /// <summary>Blood without damage: the edge of a severed limb or an opened head, whose damage is real geometry.</summary>
    Splash = 5
}

/// <summary>What the wounded surface is made of.</summary>
internal enum BodyWoundSurfaceKind
{
    Skin = 0,
    Fabric = 1,
    Armor = 2
}

/// <summary>One wound in the rest pose of a mesh. Layout matches <c>BodyWound</c> in <c>Rupture/BodyWounds</c> (80 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct BodyWound
{
    internal Vector3 Center;
    /// <summary>Half extent of the shape tile (metres).</summary>
    internal float Size;
    /// <summary>Unit projection direction: the shot, tilted toward the surface it hit.</summary>
    internal Vector3 Axis;
    internal float SpawnTime;
    /// <summary>Unit vector perpendicular to <see cref="Axis"/>; shapes are drawn out along it.</summary>
    internal Vector3 Tangent;
    internal float Stretch;
    /// <summary>Unit gravity direction within the plane perpendicular to <see cref="Axis"/>.</summary>
    internal Vector3 Down;
    /// <summary>Longest run (metres), 0 for none.</summary>
    internal float RunLength;
    internal uint Kind;
    internal uint Tile;
    internal uint RunTile;
    /// <summary>Relative amount of blood, 0..1.</summary>
    internal float Volume;

    /// <summary>Radius around <see cref="Center"/> that contains everything the shader draws for this wound.</summary>
    internal readonly float Bound => Mathf.Max(Size * Mathf.Sqrt(Stretch * Stretch + 1f), RunLength + 0.017f);

    /// <summary>
    /// Builds a wound from a rest-pose hit; <paramref name="seed"/> picks shape and rotation. <paramref name="normal"/>
    /// is the outward surface normal there: projecting mostly along it keeps shallow hits on the surface they hit.
    /// </summary>
    internal static BodyWound Create(BodyWoundKind kind, Vector3 center, Vector3 direction, Vector3 normal, Vector3 gravity, float volume, float time, uint seed)
    {
        Vector3 inward = kind == BodyWoundKind.Exit ? normal : -normal;
        Vector3 axis = (inward.normalized * 0.7f + direction.normalized * 0.3f).normalized;
        Vector3 down = gravity - axis * Vector3.Dot(gravity, axis);
        float steep = down.magnitude;
        down = steep > 1e-3f ? down / steep : Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
        float turn = Random01(seed, 1u) * Mathf.PI * 2f;
        Vector3 tangent = down * Mathf.Cos(turn) + Vector3.Cross(axis, down) * Mathf.Sin(turn);
        bool absorbed = kind == BodyWoundKind.Absorbed;
        float size = kind == BodyWoundKind.Exit ? 0.135f : kind == BodyWoundKind.Graze ? 0.075f : absorbed ? 0.075f : 0.09f;
        uint firstTile = kind == BodyWoundKind.Exit ? 16u : kind == BodyWoundKind.Graze ? 32u : absorbed ? 40u : 0u;
        uint tiles = kind == BodyWoundKind.Graze || absorbed ? 8u : 16u;
        bool runs = !absorbed && steep > 0.35f && Random01(seed, 5u) < volume;
        return new BodyWound
        {
            Center = center, Axis = axis, Tangent = tangent, Down = down, SpawnTime = time, Volume = volume, Kind = (uint)kind,
            Size = size * (0.8f + 0.45f * Random01(seed, 2u)),
            Stretch = 1f + 0.35f * Random01(seed, 3u),
            RunLength = runs ? (0.05f + 0.16f * Random01(seed, 6u)) * (0.5f + volume) : 0f,
            Tile = firstTile + (uint)(Random01(seed, 4u) * tiles) % tiles,
            RunTile = 48u + (uint)(Random01(seed, 7u) * 8f) % 8u
        };
    }

    /// <summary>The same wound in another rest space of the same scale.</summary>
    internal readonly BodyWound Transformed(in Matrix4x4 matrix)
    {
        BodyWound wound = this;
        wound.Center = matrix.MultiplyPoint3x4(Center);
        wound.Axis = matrix.MultiplyVector(Axis).normalized;
        wound.Tangent = matrix.MultiplyVector(Tangent).normalized;
        wound.Down = matrix.MultiplyVector(Down).normalized;
        return wound;
    }

    private static float Random01(uint seed, uint salt)
    {
        uint x = seed ^ (salt * 0x9E3779B9u);
        x ^= x >> 16;
        x *= 0x7feb352du;
        x ^= x >> 15;
        x *= 0x846ca68bu;
        x ^= x >> 16;
        return x / 4294967296f;
    }
}

/// <summary>
/// Rest-pose geometry of one shared mesh: CPU arrays for finding and indexing wounds and one GPU buffer (16 bytes per vertex).
/// Construction and <see cref="RestBuffer"/> belong to the main thread; the arrays never change, so workers may read them.
/// </summary>
internal sealed class BodyWoundMesh : IDisposable
{
    private static readonly List<int> TriangleScratch = new List<int>();
    private static Vector4[] _uploadScratch = Array.Empty<Vector4>();
    private GraphicsBuffer _restBuffer;

    internal readonly Vector3[] Positions;
    internal readonly Vector3[] Normals;
    /// <summary>All submeshes back to back, so a triangle's index is its submesh base plus the primitive id.</summary>
    internal readonly int[] Triangles;
    internal readonly int[] SubmeshTriangleBase;
    /// <summary>Empty for a rigid mesh.</summary>
    internal readonly Matrix4x4[] Bindposes;
    /// <summary>Bone weights of all vertices back to back, each vertex's from largest to smallest; empty for a rigid mesh.</summary>
    internal readonly BoneWeight1[] Weights;
    /// <summary>Index of each vertex's first entry in <see cref="Weights"/>, plus the total; empty for a rigid mesh.</summary>
    internal readonly int[] FirstWeight;

    internal BodyWoundMesh(Mesh mesh)
    {
        if (!Supports(mesh) || !mesh.isReadable) throw new ArgumentException("The mesh cannot carry wounds.", nameof(mesh));
        Positions = mesh.vertices;
        Normals = mesh.normals;
        SubmeshTriangleBase = new int[mesh.subMeshCount];
        int total = 0;
        for (int submesh = 0; submesh < SubmeshTriangleBase.Length; submesh++)
        {
            SubmeshTriangleBase[submesh] = total / 3;
            total += (int)mesh.GetIndexCount(submesh);
        }
        Triangles = new int[total];
        for (int submesh = 0; submesh < SubmeshTriangleBase.Length; submesh++)
        {
            mesh.GetTriangles(TriangleScratch, submesh);
            TriangleScratch.CopyTo(Triangles, SubmeshTriangleBase[submesh] * 3);
        }
        Bindposes = mesh.bindposes;
        if (Bindposes.Length == 0)
        {
            Weights = Array.Empty<BoneWeight1>();
            FirstWeight = Array.Empty<int>();
            return;
        }
        // Unity's variable-length bone weights are not in the game's engine, so a vertex has at most four.
        BoneWeight[] packed = mesh.boneWeights;
        var weights = new List<BoneWeight1>(packed.Length * 2);
        FirstWeight = new int[Positions.Length + 1];
        for (int vertex = 0; vertex < packed.Length; vertex++)
        {
            BoneWeight weight = packed[vertex];
            AddWeight(weights, weight.boneIndex0, weight.weight0);
            AddWeight(weights, weight.boneIndex1, weight.weight1);
            AddWeight(weights, weight.boneIndex2, weight.weight2);
            AddWeight(weights, weight.boneIndex3, weight.weight3);
            FirstWeight[vertex + 1] = weights.Count;
        }
        Weights = weights.ToArray();
    }

    /// <summary>From the stored data of a mesh that is not readable. Any thread.</summary>
    internal BodyWoundMesh(BodyWoundMeshSource source, Matrix4x4[] bindposes)
    {
        Positions = new Vector3[source.VertexCount];
        Normals = new Vector3[source.VertexCount];
        for (int vertex = 0; vertex < Positions.Length; vertex++)
        {
            Positions[vertex] = ReadVector(source, source.Position, vertex);
            // Packed normals are not quite unit length.
            Normals[vertex] = ReadVector(source, source.Normal, vertex).normalized;
        }
        Triangles = source.ReadTriangles(out SubmeshTriangleBase);
        Bindposes = bindposes;
        if (Bindposes.Length == 0)
        {
            Weights = Array.Empty<BoneWeight1>();
            FirstWeight = Array.Empty<int>();
            return;
        }
        var weights = new List<BoneWeight1>(Positions.Length * 2);
        FirstWeight = new int[Positions.Length + 1];
        for (int vertex = 0; vertex < Positions.Length; vertex++)
        {
            for (int i = 0; i < source.Weight.Dimension; i++)
            {
                float weight = source.ReadReal(source.Weight, vertex, i);
                if (!(weight > 0f)) continue;
                int bone = source.ReadBone(vertex, i);
                if (bone >= Bindposes.Length) throw new InvalidOperationException("bone " + bone + " is outside the mesh's " + Bindposes.Length + " bind poses");
                // Stored in the order the modeller left them.
                int at = weights.Count;
                while (at > FirstWeight[vertex] && weights[at - 1].weight < weight) at--;
                weights.Insert(at, new BoneWeight1 { boneIndex = bone, weight = weight });
            }
            FirstWeight[vertex + 1] = weights.Count;
        }
        Weights = weights.ToArray();
    }

    private static Vector3 ReadVector(BodyWoundMeshSource source, in BodyWoundMeshSource.Channel channel, int vertex) =>
        new Vector3(source.ReadReal(channel, vertex, 0), source.ReadReal(channel, vertex, 1), source.ReadReal(channel, vertex, 2));

    private static void AddWeight(List<BoneWeight1> weights, int bone, float weight)
    {
        if (weight > 0f) weights.Add(new BoneWeight1 { boneIndex = bone, weight = weight });
    }

    /// <summary>The bone that carries most of the vertex.</summary>
    internal int DominantBone(int vertex) => FirstWeight[vertex] < FirstWeight[vertex + 1] ? Weights[FirstWeight[vertex]].boneIndex : 0;

    /// <summary>Whether wounds can be drawn on the mesh: triangles only, one normal per vertex. An unreadable one needs its stored data.</summary>
    internal static bool Supports(Mesh mesh)
    {
        if (mesh == null || mesh.vertexCount == 0 || !mesh.HasVertexAttribute(VertexAttribute.Normal)) return false;
        for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
            if (mesh.GetTopology(submesh) != MeshTopology.Triangles) return false;
        return true;
    }

    /// <summary>Rest position and packed rest normal per vertex; created on first use.</summary>
    internal GraphicsBuffer RestBuffer
    {
        get
        {
            if (_restBuffer != null) return _restBuffer;
            int count = Positions.Length;
            if (_uploadScratch.Length < count) _uploadScratch = new Vector4[count];
            Vector4[] rest = _uploadScratch;
            for (int i = 0; i < count; i++)
            {
                Vector3 p = Positions[i];
                rest[i] = new Vector4(p.x, p.y, p.z, PackNormal(Normals[i]));
            }
            _restBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, 16);
            _restBuffer.SetData(rest, 0, 0, count);
            return _restBuffer;
        }
    }

    public void Dispose()
    {
        _restBuffer?.Release();
        _restBuffer = null;
    }

    private static float PackNormal(Vector3 normal)
    {
        uint x = (uint)Mathf.RoundToInt((Mathf.Clamp(normal.x, -1f, 1f) + 1f) * 511.5f);
        uint y = (uint)Mathf.RoundToInt((Mathf.Clamp(normal.y, -1f, 1f) + 1f) * 511.5f);
        uint z = (uint)Mathf.RoundToInt((Mathf.Clamp(normal.z, -1f, 1f) + 1f) * 511.5f);
        // Bits 30 and 31 stay clear, so the value is never NaN or infinity.
        return BitConverter.Int32BitsToSingle((int)(x | y << 10 | z << 20));
    }
}

/// <summary>
/// The wounds of one renderer: the last 255 records and, per triangle, up to eight indices into them.
/// Adding a wound costs one pass over the mesh's triangles; drawing costs one <c>DrawRenderer</c> per submesh.
/// </summary>
/// <remarks>
/// Construction, <see cref="FindTriangles"/> and <see cref="Add(in BodyWound, int)"/> touch no Unity object, so a surface
/// may be filled by a worker before the main thread takes it over. Everything else belongs to the main thread.
/// </remarks>
internal sealed class BodyWoundSurface : IDisposable
{
    internal const string ShaderName = "Rupture/BodyWounds";
    internal const int MaximumWounds = 255;
    internal const int WoundsPerTriangle = 8;
    private const int WoundStride = 80;
    /// <summary>Cosine between a surface and the shot below which the shader draws nothing (its <c>facing</c> term).</summary>
    private const float FacingLimit = 0f;

    private static readonly int WoundsId = Shader.PropertyToID("_BodyWounds");
    private static readonly int TrianglesId = Shader.PropertyToID("_BodyWoundTriangles");
    private static readonly int VerticesId = Shader.PropertyToID("_BodyWoundVertices");
    private static readonly int RestId = Shader.PropertyToID("_BodyWoundRest");
    private static readonly int TriangleBaseId = Shader.PropertyToID("_BodyWoundTriangleBase");
    private static readonly int SurfaceId = Shader.PropertyToID("_BodyWoundSurface");

    private readonly Renderer _renderer;
    private readonly BodyWoundMesh _mesh;
    private readonly BodyWound[] _wounds = new BodyWound[MaximumWounds];
    private readonly ushort[] _bones = new ushort[MaximumWounds];
    private readonly List<int> _found = new List<int>();
    private int _next;
    private readonly byte[] _slots;
    private readonly uint[] _vertexBits;
    private GraphicsBuffer _woundBuffer;
    private GraphicsBuffer _triangleBuffer;
    private GraphicsBuffer _vertexBuffer;
    private bool _dirty;

    internal BodyWoundSurface(Renderer renderer, BodyWoundMesh mesh, BodyWoundSurfaceKind kind)
    {
        _renderer = renderer;
        _mesh = mesh;
        Kind = kind;
        int triangles = mesh.Triangles.Length / 3;
        _slots = new byte[triangles * WoundsPerTriangle];
        _vertexBits = new uint[(mesh.Positions.Length + 31) / 32];
        _dirty = true;
    }

    internal BodyWoundMesh Rest => _mesh;
    /// <summary>When the surface was last recorded for a camera; owned by <see cref="BodyWoundCameras"/>.</summary>
    internal float LastDrawn { get; set; }
    /// <summary>One bit per submesh to draw. Glass is not in the G-buffer, and a submesh without a material is not drawn at all.</summary>
    internal uint OpaqueSubmeshes { get; set; } = uint.MaxValue;

    /// <summary>Set while <see cref="BodyWoundCameras"/> draws the surface.</summary>
    internal BodyWoundVisibility Visibility { get; set; }

    /// <summary>
    /// Whether the renderer is in the depth buffer of <paramref name="camera"/>. Drawing a hidden LOD, or a first-person body
    /// that only casts a shadow, would put blood on whatever is there instead.
    /// </summary>
    internal bool IsDrawnBy(Camera camera, int pass) => Count > 0 && Visibility != null && Visibility.IsSeenBy(camera, pass) &&
        _renderer.shadowCastingMode != ShadowCastingMode.ShadowsOnly && !_renderer.forceRenderingOff;

    internal BodyWoundSurfaceKind Kind { get; set; }
    internal int Count { get; private set; }
    internal bool HasGpuBuffers => _woundBuffer != null;
    /// <summary>Wound index plus one per triangle slot, 0 for free; for checks.</summary>
    internal byte[] Slots => _slots;
    internal Renderer Renderer => _renderer;
    /// <summary>GPU bytes owned by this renderer alone.</summary>
    internal long GpuBytes => (long)MaximumWounds * WoundStride + _slots.Length + _vertexBits.Length * 4L;

    internal void Clear()
    {
        Count = _next = 0;
        Array.Clear(_slots, 0, _slots.Length);
        Array.Clear(_vertexBits, 0, _vertexBits.Length);
        _dirty = true;
    }

    internal ref readonly BodyWound this[int index] => ref _wounds[index];

    /// <summary>The bone whose pose placed the wound; 0 for rigid meshes.</summary>
    internal int BoneOf(int index) => _bones[index];

    /// <summary>Registers <paramref name="wound"/> on every triangle it can reach.</summary>
    /// <returns>The number of triangles it was added to; 0 when it misses the mesh.</returns>
    internal int Add(in BodyWound wound, int bone = 0)
    {
        FindTriangles(_mesh, wound, _found);
        Add(wound, bone, _found);
        return _found.Count;
    }

    /// <summary>Registers <paramref name="wound"/> on <paramref name="triangles"/> of this mesh; the oldest wound makes room once the list is full.</summary>
    internal void Add(in BodyWound wound, int bone, List<int> triangles)
    {
        if (triangles.Count == 0) return;
        int index = _next;
        _next = (_next + 1) % MaximumWounds;
        if (Count == MaximumWounds) Remove((byte)(index + 1));
        else Count++;
        _wounds[index] = wound;
        _bones[index] = (ushort)bone;
        int[] indices = _mesh.Triangles;
        for (int i = 0; i < triangles.Count; i++)
        {
            int triangle = triangles[i];
            Insert(triangle, (byte)(index + 1), wound.Size);
            for (int corner = triangle * 3; corner < triangle * 3 + 3; corner++)
                _vertexBits[indices[corner] >> 5] |= 1u << (indices[corner] & 31);
        }
        _dirty = true;
    }

    /// <summary>Whether a wound of the same kind already sits within <paramref name="distance"/> and <paramref name="seconds"/> of this one.</summary>
    internal bool HasTwin(in BodyWound wound, float distance, float seconds)
    {
        for (int i = 0; i < Count; i++)
            if (_wounds[i].Kind == wound.Kind && Mathf.Abs(_wounds[i].SpawnTime - wound.SpawnTime) < seconds &&
                (_wounds[i].Center - wound.Center).sqrMagnitude < distance * distance) return true;
        return false;
    }

    /// <summary>Lists the triangles of <paramref name="mesh"/> the shader could draw <paramref name="wound"/> on.</summary>
    internal static void FindTriangles(BodyWoundMesh mesh, in BodyWound wound, List<int> triangles)
    {
        triangles.Clear();
        int[] indices = mesh.Triangles;
        Vector3[] positions = mesh.Positions;
        Vector3[] normals = mesh.Normals;
        float bound = wound.Bound;
        Vector3 low = wound.Center - new Vector3(bound, bound, bound), high = wound.Center + new Vector3(bound, bound, bound);
        float side = wound.Kind == (uint)BodyWoundKind.Exit ? 1f : -1f;
        for (int triangle = 0, i = 0; i < indices.Length; triangle++, i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            ref readonly Vector3 pa = ref positions[a];
            ref readonly Vector3 pb = ref positions[b];
            ref readonly Vector3 pc = ref positions[c];
            if (pa.x < low.x && pb.x < low.x && pc.x < low.x || pa.x > high.x && pb.x > high.x && pc.x > high.x ||
                pa.y < low.y && pb.y < low.y && pc.y < low.y || pa.y > high.y && pb.y > high.y && pc.y > high.y ||
                pa.z < low.z && pb.z < low.z && pc.z < low.z || pa.z > high.z && pb.z > high.z && pc.z > high.z) continue;
            // The shader ignores surfaces that face away from the shot.
            if (Vector3.Dot(normals[a], wound.Axis) * side <= FacingLimit && Vector3.Dot(normals[b], wound.Axis) * side <= FacingLimit &&
                Vector3.Dot(normals[c], wound.Axis) * side <= FacingLimit) continue;
            triangles.Add(triangle);
        }
    }

    /// <summary>Uploads changes. Call before rendering.</summary>
    /// <returns>True when the GPU buffers were created, so recorded draws that bind the old ones are stale.</returns>
    internal bool Upload()
    {
        bool created = _woundBuffer == null;
        if (created)
        {
            _woundBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaximumWounds, WoundStride);
            _triangleBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _slots.Length / WoundsPerTriangle, WoundsPerTriangle);
            _vertexBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _vertexBits.Length, 4);
        }
        else if (!_dirty) return false;
        _dirty = false;
        if (Count > 0) _woundBuffer.SetData(_wounds, 0, 0, Count);
        _triangleBuffer.SetData(_slots);
        _vertexBuffer.SetData(_vertexBits);
        return created;
    }

    /// <summary>Records the draw. The caller has bound the G-buffer targets, depth and <c>_NormalsCopy</c>.</summary>
    internal void AppendDraw(CommandBuffer buffer, Material material)
    {
        buffer.SetGlobalBuffer(WoundsId, _woundBuffer);
        buffer.SetGlobalBuffer(TrianglesId, _triangleBuffer);
        buffer.SetGlobalBuffer(VerticesId, _vertexBuffer);
        buffer.SetGlobalBuffer(RestId, _mesh.RestBuffer);
        buffer.SetGlobalInt(SurfaceId, (int)Kind);
        for (int submesh = 0; submesh < _mesh.SubmeshTriangleBase.Length && submesh < 32; submesh++)
        {
            if ((OpaqueSubmeshes >> submesh & 1u) == 0u) continue;
            buffer.SetGlobalInt(TriangleBaseId, _mesh.SubmeshTriangleBase[submesh]);
            buffer.DrawRenderer(_renderer, material, submesh, 0);
        }
    }

    /// <summary>Frees the GPU buffers; the next <see cref="Upload"/> recreates them from the kept records.</summary>
    public void Dispose()
    {
        _woundBuffer?.Release();
        _triangleBuffer?.Release();
        _vertexBuffer?.Release();
        _woundBuffer = _triangleBuffer = _vertexBuffer = null;
    }

    /// <summary>Takes a free slot, or the smallest wound's when the triangle is full.</summary>
    private void Insert(int triangle, byte id, float size)
    {
        int first = triangle * WoundsPerTriangle, smallest = -1;
        for (int slot = first; slot < first + WoundsPerTriangle; slot++)
        {
            if (_slots[slot] == 0)
            {
                _slots[slot] = id;
                return;
            }
            float other = _wounds[_slots[slot] - 1].Size;
            if (other > size) continue;
            size = other;
            smallest = slot;
        }
        if (smallest >= 0) _slots[smallest] = id;
    }

    /// <summary>Takes a wound off every triangle. The shader stops at the first free slot, so the later ones move up.</summary>
    private void Remove(byte id)
    {
        for (int slot = Array.IndexOf(_slots, id); slot >= 0; slot = Array.IndexOf(_slots, id, slot + 1))
        {
            int last = slot / WoundsPerTriangle * WoundsPerTriangle + WoundsPerTriangle - 1;
            for (int i = slot; i < last; i++) _slots[i] = _slots[i + 1];
            _slots[last] = 0;
        }
    }
}

/// <summary>The shared sheet of 64 precomputed wound shapes, drawn once on the GPU.</summary>
internal static class BodyWoundSheet
{
    internal const string ShaderName = "Hidden/Rupture/BodyWoundSheet";
    internal const int Resolution = 2048;
    internal static readonly int SheetId = Shader.PropertyToID("_BodyWoundSheet");

    /// <summary>Renders the sheet; the caller owns the texture.</summary>
    internal static RenderTexture Create(Shader shader)
    {
        var sheet = new RenderTexture(Resolution, Resolution, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
        {
            name = "Rupture body wound sheet", useMipMap = true, autoGenerateMips = false, wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear, anisoLevel = 4, hideFlags = HideFlags.HideAndDontSave
        };
        sheet.Create();
        var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        Graphics.Blit(null, sheet, material);
        sheet.GenerateMips();
        if (Application.isPlaying) UnityEngine.Object.Destroy(material);
        else UnityEngine.Object.DestroyImmediate(material);
        return sheet;
    }
}
}
