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
    private const int Capacity = 32768;
    private const CameraEvent DrawEvent = CameraEvent.BeforeReflections;
    private static readonly int NormalsCopyId = Shader.PropertyToID("_NormalsCopy");
    private static readonly int ThermalVisionId = Shader.PropertyToID("_ThermalVisionOn");
    private static readonly int WeatherDepthMapId = Shader.PropertyToID("_WeatherDepthMap");
    private static readonly int MapStartId = Shader.PropertyToID("_MapStart");
    private static readonly int MapScaleId = Shader.PropertyToID("_MapScale");
    private static readonly int SurfaceWetBiasId = Shader.PropertyToID("_SurfaceWetBias");
    private static readonly int SurfaceWetIntensityId = Shader.PropertyToID("_SurfaceWetIntensity");

    /// <summary>Blood clock in seconds; record spawn times use the same clock.</summary>
    public float BloodTime;
    /// <summary>Seconds until a thin film is fully dry; thick blood takes up to 1.5x longer.</summary>
    public float DryTime = 300f;
    public bool ThermalVision;
    public float CullDistance = 100f;
    /// <summary>Rain clock (rain-wetness seconds); records spawn at 0, so this is the rain they have seen.</summary>
    public float RainTime;
    /// <summary>EFT's current surface wetness, 0..1.</summary>
    public float SurfaceWetness;

    private readonly Dictionary<Camera, Recorded> _cameras = new Dictionary<Camera, Recorded>();
    private BloodSplatRenderer _renderer;
    private Texture2D _coverMap;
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

    /// <summary>When set, the whole fixture lies under open sky (no rain cover).</summary>
    internal bool OpenSky
    {
        set
        {
            _coverMap.SetPixels(new[] { new Color(0f, 0f, 0f), new Color(value ? 0f : 1f, 0f, 0f) });
            _coverMap.Apply(false, false);
        }
    }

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
        // Stand-in for EFT's rain cover map over a 100 m square: the half with x < -1 is open
        // sky, the half with x > -1 lies under cover (a height of 1 is above every surface).
        _coverMap = new Texture2D(2, 1, TextureFormat.RFloat, false, true)
        {
            filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave
        };
        _coverMap.SetPixels(new[] { new Color(0f, 0f, 0f), new Color(1f, 0f, 0f) });
        _coverMap.Apply(false, false);
        Shader.SetGlobalTexture(WeatherDepthMapId, _coverMap);
        Shader.SetGlobalVector(MapStartId, new Vector4(-51f, -10f, -50f, 0f));
        Shader.SetGlobalVector(MapScaleId, new Vector4(0.01f, 0.01f, 0.01f, 0f));
        Shader.SetGlobalFloat(SurfaceWetBiasId, 0.0016f);
        Camera.onPreCull += Attach;
    }

    private void OnDisable()
    {
        Camera.onPreCull -= Attach;
        DetachAll();
        _renderer?.Dispose();
        _renderer = null;
        Shader.SetGlobalFloat(ThermalVisionId, 0f);
        Shader.SetGlobalVector(MapScaleId, Vector4.zero);
        DestroyImmediate(_coverMap);
        _coverMap = null;
    }

    /// <summary>Pushes the clock and settings and uploads changed records.</summary>
    internal void Apply()
    {
        if (_renderer == null) return;
        Shader.SetGlobalFloat(BloodSplatRenderer.TimeId, BloodTime);
        Shader.SetGlobalFloat(BloodSplatRenderer.DryTimeId, DryTime);
        Shader.SetGlobalFloat(BloodSplatRenderer.CullDistanceId, CullDistance);
        Shader.SetGlobalFloat(ThermalVisionId, ThermalVision ? 1f : 0f);
        Shader.SetGlobalFloat(BloodSplatRenderer.RainTimeId, RainTime);
        Shader.SetGlobalFloat(SurfaceWetIntensityId, SurfaceWetness);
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
