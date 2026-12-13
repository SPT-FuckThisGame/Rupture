#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using Rupture.Dismemberment.Classes.BloodStreams;
using UnityEngine;
using UnityEngine.Rendering;

namespace Rupture.UnityPreview.BloodStreams
{
/// <summary>
/// Owns a <see cref="BloodSplatRenderer"/> in the fixture scene and reproduces EFT's
/// static decal command buffer on every deferred camera (scene view included): copy
/// GBuffer2 to <c>_NormalsCopy</c>, bind GBuffer0-2 plus RT3, draw, release. The
/// buffer is recorded once per camera, like EFT's, and only re-recorded when HDR changes.
/// It runs at BeforeReflections, not EFT's BeforeLighting: EFT computes ambient and
/// probe reflections from the G-buffer after lighting (Custom Ambient), so decals get
/// reflections there; stock Unity reflects at the reflections pass, before BeforeLighting.
/// </summary>
[ExecuteAlways]
public sealed class ProceduralBloodPreview : MonoBehaviour
{
    private const int Capacity = 16384;
    private const CameraEvent DrawEvent = CameraEvent.BeforeReflections;
    private static readonly int NormalsCopyId = Shader.PropertyToID("_NormalsCopy");
    private static readonly int ThermalVisionId = Shader.PropertyToID("_ThermalVisionOn");

    /// <summary>Blood clock in seconds; record spawn times use the same clock.</summary>
    public float BloodTime;
    /// <summary>Seconds until a thin film is fully dry; thick blood takes up to 1.5x longer.</summary>
    public float DryTime = 300f;
    public bool ThermalVision;
    public float CullDistance = 100f;

    private readonly Dictionary<Camera, Recorded> _cameras = new Dictionary<Camera, Recorded>();
    private BloodSplatRenderer _renderer;
    private bool _suppressed;

    private readonly struct Recorded
    {
        internal readonly CommandBuffer Buffer;
        internal readonly bool Hdr;

        internal Recorded(CommandBuffer buffer, bool hdr)
        {
            Buffer = buffer;
            Hdr = hdr;
        }
    }

    internal BloodSplatRenderer Renderer => _renderer;

    /// <summary>When set, no camera draws blood (baseline renders).</summary>
    internal bool Suppressed
    {
        get => _suppressed;
        set
        {
            _suppressed = value;
            if (value) DetachAll();
        }
    }

    private void OnEnable()
    {
        Shader shader = Shader.Find(BloodSplatRenderer.ShaderName);
        if (shader == null) throw new InvalidOperationException(BloodSplatRenderer.ShaderName + " is not in the fixture project.");
        _renderer = new BloodSplatRenderer(shader, Capacity);
        // The fixture has no light-probe group; the decal still gets the ambient probe
        // through ShadeSH9, matching EFT's LIGHTPROBE_SH variant.
        _renderer.Material.EnableKeyword("LIGHTPROBE_SH");
        Camera.onPreCull += Attach;
    }

    private void OnDisable()
    {
        Camera.onPreCull -= Attach;
        DetachAll();
        _renderer?.Dispose();
        _renderer = null;
        Shader.SetGlobalFloat(ThermalVisionId, 0f);
    }

    /// <summary>Pushes the clock and settings and uploads changed records.</summary>
    internal void Apply()
    {
        if (_renderer == null) return;
        Shader.SetGlobalFloat(BloodSplatRenderer.TimeId, BloodTime);
        Shader.SetGlobalFloat(BloodSplatRenderer.DryTimeId, DryTime);
        Shader.SetGlobalFloat(BloodSplatRenderer.CullDistanceId, CullDistance);
        Shader.SetGlobalFloat(ThermalVisionId, ThermalVision ? 1f : 0f);
        _renderer.Upload();
    }

    private void Attach(Camera camera)
    {
        if (_renderer == null || _suppressed || camera.actualRenderingPath != RenderingPath.DeferredShading) return;
        Apply();
        if (_cameras.TryGetValue(camera, out Recorded recorded))
        {
            if (recorded.Hdr == camera.allowHDR) return;
            Detach(camera, recorded);
        }
        var buffer = new CommandBuffer { name = "Rupture procedural blood (fixture)" };
        buffer.GetTemporaryRT(NormalsCopyId, -1, -1);
        buffer.Blit(BuiltinRenderTextureType.GBuffer2, NormalsCopyId);
        buffer.SetRenderTarget(new RenderTargetIdentifier[]
        {
            BuiltinRenderTextureType.GBuffer0,
            BuiltinRenderTextureType.GBuffer1,
            BuiltinRenderTextureType.GBuffer2,
            camera.allowHDR ? BuiltinRenderTextureType.CameraTarget : BuiltinRenderTextureType.GBuffer3
        }, BuiltinRenderTextureType.CameraTarget);
        _renderer.AppendDraw(buffer);
        buffer.ReleaseTemporaryRT(NormalsCopyId);
        camera.AddCommandBuffer(DrawEvent, buffer);
        _cameras[camera] = new Recorded(buffer, camera.allowHDR);
    }

    private void DetachAll()
    {
        foreach (KeyValuePair<Camera, Recorded> entry in _cameras)
        {
            if (entry.Key != null) entry.Key.RemoveCommandBuffer(DrawEvent, entry.Value.Buffer);
            entry.Value.Buffer.Release();
        }
        _cameras.Clear();
    }

    private void Detach(Camera camera, Recorded recorded)
    {
        camera.RemoveCommandBuffer(DrawEvent, recorded.Buffer);
        recorded.Buffer.Release();
        _cameras.Remove(camera);
    }
}
}
#endif
