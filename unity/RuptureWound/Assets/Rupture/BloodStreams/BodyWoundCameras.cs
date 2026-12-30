using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_5_3_OR_NEWER
using MaterialList = System.Collections.Generic.List<UnityEngine.Material>;
#else
using MaterialList = Il2CppSystem.Collections.Generic.List<UnityEngine.Material>;
#endif

namespace Rupture.Dismemberment.Classes.BloodStreams
{
/// <summary>
/// Draws wounded surfaces into every eligible camera's G-buffer. A camera's command buffer is recorded in
/// <see cref="Camera.onPreRender"/>, after Unity has picked the visible renderers and LODs of that frame, and only when
/// the set of drawn surfaces changed. A camera that sees no wounds gets an empty buffer.
/// </summary>
/// <remarks>Main thread only.</remarks>
internal sealed class BodyWoundCameras : IDisposable
{
    /// <summary>Unity's last opaque queue; the game's assemblies lack the named constant.</summary>
    private const int LastOpaqueQueue = 2500;
    private static readonly int NormalsCopyId = Shader.PropertyToID("_NormalsCopy");

    private sealed class Attached
    {
        internal Camera Camera;
        internal readonly CommandBuffer Buffer = new CommandBuffer { name = "Rupture body wounds" };
        internal readonly List<BodyWoundSurface> Drawn = new List<BodyWoundSurface>();
        internal int Version = -1;
        internal int Pass;
        internal bool Hdr;
    }

    private readonly Material _material;
    private readonly CameraEvent _drawEvent;
    private readonly Func<Camera, bool> _isEligible;
    // Keyed by instance id: one camera can reach the callbacks through more than one wrapper.
    private readonly Dictionary<int, Attached> _cameras = new Dictionary<int, Attached>(4);
    private readonly List<int> _stale = new List<int>(4);
    private readonly MaterialList _materials = new MaterialList();
    // Held so that the same delegates are removed again.
    private readonly Camera.CameraCallback _preCull, _preRender;
    private readonly List<BodyWoundSurface> _surfaces = new List<BodyWoundSurface>();
    private readonly List<BodyWoundSurface> _visible = new List<BodyWoundSurface>();
    private int _version;

    internal BodyWoundCameras(Material material, CameraEvent drawEvent, Func<Camera, bool> isEligible)
    {
        _material = material;
        _drawEvent = drawEvent;
        _isEligible = isEligible;
#if UNITY_5_3_OR_NEWER
        _preCull = Attach;
        _preRender = Record;
        Camera.onPreCull += _preCull;
        Camera.onPreRender += _preRender;
#else
        _preCull = (Action<Camera>)Attach;
        _preRender = (Action<Camera>)Record;
        Camera.onPreCull = Il2CppSystem.Delegate.Combine(Camera.onPreCull, _preCull).Cast<Camera.CameraCallback>();
        Camera.onPreRender = Il2CppSystem.Delegate.Combine(Camera.onPreRender, _preRender).Cast<Camera.CameraCallback>();
#endif
    }

    /// <summary>How often a camera's buffer was recorded.</summary>
    internal int Recordings { get; private set; }

    internal void Add(BodyWoundSurface surface)
    {
        GameObject host = surface.Renderer.gameObject;
        surface.Visibility = host.TryGetComponent(out BodyWoundVisibility existing) ? existing : host.AddComponent<BodyWoundVisibility>();
        surface.Renderer.GetSharedMaterials(_materials);
        uint opaque = 0u;
        for (int i = 0; i < _materials.Count && i < 32; i++)
            if (_materials[i] != null && _materials[i].renderQueue <= LastOpaqueQueue) opaque |= 1u << i;
        surface.OpaqueSubmeshes = opaque;
        _materials.Clear();
        _surfaces.Add(surface);
    }

    /// <summary>Stops drawing <paramref name="surface"/>; the caller may dispose it afterwards.</summary>
    internal void Remove(BodyWoundSurface surface)
    {
        // Recorded buffers may still bind its GPU buffers.
        if (_surfaces.Remove(surface)) _version++;
    }

    /// <summary>Frees the GPU buffers of surfaces no camera has drawn since <paramref name="time"/>.</summary>
    internal void ReleaseUnseen(float time)
    {
        for (int i = 0; i < _surfaces.Count; i++)
        {
            if (!_surfaces[i].HasGpuBuffers || _surfaces[i].LastDrawn >= time) continue;
            _surfaces[i].Dispose();
            _version++;
        }
    }

    public void Dispose()
    {
#if UNITY_5_3_OR_NEWER
        Camera.onPreCull -= _preCull;
        Camera.onPreRender -= _preRender;
#else
        Camera.onPreCull = Il2CppSystem.Delegate.Remove(Camera.onPreCull, _preCull)?.Cast<Camera.CameraCallback>();
        Camera.onPreRender = Il2CppSystem.Delegate.Remove(Camera.onPreRender, _preRender)?.Cast<Camera.CameraCallback>();
#endif
        foreach (Attached attached in _cameras.Values)
        {
            if (attached.Camera != null) attached.Camera.RemoveCommandBuffer(_drawEvent, attached.Buffer);
            attached.Buffer.Release();
        }
        _cameras.Clear();
        _surfaces.Clear();
    }

    private void Attach(Camera camera)
    {
        BodyWoundVisibility.Pass++;
        int id = camera.GetHashCode();
        if (_cameras.TryGetValue(id, out Attached attached))
        {
            attached.Pass = BodyWoundVisibility.Pass;
            return;
        }
        if (_surfaces.Count == 0 || !_isEligible(camera)) return;
        PruneDestroyedCameras();
        attached = new Attached { Camera = camera, Pass = BodyWoundVisibility.Pass };
        camera.AddCommandBuffer(_drawEvent, attached.Buffer);
        _cameras.Add(id, attached);
    }

    private void Record(Camera camera)
    {
        if (!_cameras.TryGetValue(camera.GetHashCode(), out Attached attached)) return;
        _visible.Clear();
        for (int i = 0; i < _surfaces.Count; i++)
        {
            BodyWoundSurface surface = _surfaces[i];
            if (!surface.IsDrawnBy(camera, attached.Pass)) continue;
            surface.LastDrawn = Time.realtimeSinceStartup;
            if (surface.Upload()) _version++;
            _visible.Add(surface);
        }
        bool hdr = camera.allowHDR;
        if (attached.Version == _version && attached.Hdr == hdr && IsSame(attached.Drawn, _visible)) return;
        attached.Version = _version;
        attached.Hdr = hdr;
        attached.Drawn.Clear();
        attached.Drawn.AddRange(_visible);
        Recordings++;
        CommandBuffer buffer = attached.Buffer;
        buffer.Clear();
        if (_visible.Count == 0) return;
        // EFT's own static decal sequence: the bump needs the surface normal while the pass writes it.
        buffer.GetTemporaryRT(NormalsCopyId, -1, -1);
        buffer.Blit(BuiltinRenderTextureType.GBuffer2, NormalsCopyId);
        buffer.SetRenderTarget(new RenderTargetIdentifier[]
        {
            BuiltinRenderTextureType.GBuffer0,
            BuiltinRenderTextureType.GBuffer1,
            BuiltinRenderTextureType.GBuffer2,
            hdr ? BuiltinRenderTextureType.CameraTarget : BuiltinRenderTextureType.GBuffer3
        }, BuiltinRenderTextureType.CameraTarget);
        for (int i = 0; i < _visible.Count; i++) _visible[i].AppendDraw(buffer, _material);
        buffer.ReleaseTemporaryRT(NormalsCopyId);
    }

    private static bool IsSame(List<BodyWoundSurface> left, List<BodyWoundSurface> right)
    {
        if (left.Count != right.Count) return false;
        for (int i = 0; i < left.Count; i++)
            if (!ReferenceEquals(left[i], right[i])) return false;
        return true;
    }

    /// <summary>Scope cameras come and go; drop the buffers of destroyed ones when a camera is added.</summary>
    private void PruneDestroyedCameras()
    {
        _stale.Clear();
        foreach (KeyValuePair<int, Attached> entry in _cameras)
        {
            if (entry.Value.Camera != null) continue;
            entry.Value.Buffer.Release();
            _stale.Add(entry.Key);
        }
        for (int i = 0; i < _stale.Count; i++) _cameras.Remove(_stale[i]);
    }
}
}
