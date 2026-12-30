using System;
using System.Collections.Generic;
using EFT.CameraControl;
using UnityEngine;
using UnityEngine.Rendering;

namespace Rupture.Dismemberment.Classes.BloodStreams;

/// <summary>
/// Procedural environment blood in raid. Owns the <see cref="BloodSplatRenderer"/> and its
/// <see cref="BloodStainWriter"/>, attaches one command buffer per eligible camera, and pushes
/// the blood clock. The command buffer repeats EFT's static decal buffer (KB note
/// <c>effects/deferred-decal-shader-gbuffer-contract.md</c>): copy GBuffer2 to <c>_NormalsCopy</c>,
/// bind GBuffer0-2 plus RT3 with the camera depth, draw, release, at <see cref="CameraEvent.BeforeLighting"/>.
/// It is recorded once per camera; the draw reads its instance count from the GPU, so new
/// stains never re-record it. While this is off or unavailable, callers keep EFT's stock stamps.
/// </summary>
/// <remarks>Main thread only.</remarks>
internal static class EnvironmentBlood
{
    private const CameraEvent DrawEvent = CameraEvent.BeforeLighting;
    private const string OpticCameraTag = "OpticCamera";
    private const float CullDistance = 150f;
    /// <summary>Frame gaps longer than this (loading, pauses) do not count as rain.</summary>
    private const float MaximumRainStep = 0.5f;
    /// <summary>EFT's instantaneous rain amount, 0..1 (<c>RainController.Intensity</c>, set every frame).</summary>
    private static readonly int RainIntensityId = Shader.PropertyToID("_RainIntensity");
    private static readonly int NormalsCopyId = Shader.PropertyToID("_NormalsCopy");

    private readonly struct Attached
    {
        internal readonly Camera Camera;
        internal readonly CommandBuffer Buffer;
        internal readonly bool Hdr;

        internal Attached(Camera camera, CommandBuffer buffer, bool hdr)
        {
            Camera = camera;
            Buffer = buffer;
            Hdr = hdr;
        }
    }

    // Keyed by native pointer: one camera can reach the callback through more than one wrapper.
    private static readonly Dictionary<IntPtr, Attached> Cameras = new Dictionary<IntPtr, Attached>(4);
    private static readonly List<IntPtr> StaleCameras = new List<IntPtr>(4);
    private static readonly Camera.CameraCallback PreCull = (Action<Camera>)OnPreCull;
    private static BloodSplatRenderer _renderer;
    private static BloodStainWriter _writer;
    private static bool _subscribed;
    private static bool _failed;
    private static float _lastUpdate = float.NaN;
    private static float _rainTime;

    /// <summary>
    /// Whether Rupture's own blood replaces EFT's timer-driven heavy-bleeding stamps: the renderer
    /// is live and Rupture blood effects (which emit the drops) are on.
    /// </summary>
    internal static bool ReplacesStockBleeding => _writer != null && RuptureConfiguration.EnableBloodEffects?.Value == true;

    /// <summary>
    /// Returns the writer when procedural blood is enabled and ready, creating the renderer on
    /// first use. <see langword="false"/> means the caller paints EFT's stock decals instead:
    /// disabled, headless, bundle still loading, or unsupported (logged once).
    /// </summary>
    internal static bool TryGetWriter(out BloodStainWriter writer)
    {
        writer = _writer;
        if (writer != null) return true;
        if (_failed || RuptureConfiguration.ProceduralEnvironmentBlood?.Value != true || MultiplayerRuntime.Current.IsHeadless) return false;
        Shader shader = WoundResources.GetShader(BloodSplatRenderer.ShaderName);
        if (shader == null)
        {
            if (WoundResources.IsLoading) return false;
            Disable(BloodSplatRenderer.ShaderName + " is not in the loaded bundles.");
            return false;
        }
        try
        {
            _renderer = new BloodSplatRenderer(shader, RuptureConfiguration.EnvironmentBloodCapacity.Value);
            // EFT's decals take ambient from the SH probe in this variant; so does the blood.
            _renderer.Material.EnableKeyword("LIGHTPROBE_SH");
        }
        catch (Exception exception)
        {
            _renderer?.Dispose();
            _renderer = null;
            Disable(exception.Message);
            return false;
        }
        _writer = new BloodStainWriter(_renderer) { RainTime = _rainTime };
        Shader.SetGlobalFloat(BloodSplatRenderer.CullDistanceId, CullDistance);
        Camera.onPreCull = Il2CppSystem.Delegate.Combine(Camera.onPreCull, PreCull).Cast<Camera.CameraCallback>();
        _subscribed = true;
        writer = _writer;
        return true;
    }

    /// <summary>Pushes the blood and rain clocks and uploads changed records. Once per frame, after painting.</summary>
    /// <param name="now">The clock record spawn times use (<see cref="Time.realtimeSinceStartup"/>).</param>
    internal static void Update(float now)
    {
        if (_renderer == null) return;
        if (RuptureConfiguration.ProceduralEnvironmentBlood?.Value != true)
        {
            Shutdown();
            return;
        }
        // The rain clock integrates EFT's rain amount; a stain washes with the rain since it landed.
        float step = float.IsNaN(_lastUpdate) ? 0f : Mathf.Clamp(now - _lastUpdate, 0f, MaximumRainStep);
        _lastUpdate = now;
        _rainTime += step * Mathf.Clamp01(Shader.GetGlobalFloat(RainIntensityId));
        _writer.RainTime = _rainTime;
        Shader.SetGlobalFloat(BloodSplatRenderer.RainTimeId, _rainTime);
        Shader.SetGlobalFloat(BloodSplatRenderer.DryTimeId, RuptureConfiguration.EnvironmentBloodDryTime.Value);
        Shader.SetGlobalFloat(BloodSplatRenderer.TimeId, now);
        _renderer.Upload();
    }

    /// <summary>Removes every stain and camera buffer (raid end, blood disabled). Keeps the GPU buffers for the next raid.</summary>
    internal static void Reset()
    {
        DetachAll();
        if (_renderer == null) return;
        if (_renderer.Capacity != RuptureConfiguration.EnvironmentBloodCapacity.Value)
        {
            // The capacity setting applies from the next raid.
            Shutdown();
            return;
        }
        _writer.Clear();
        _renderer.Upload();
    }

    /// <summary>Removes every stain mid-raid but keeps the renderer and its camera buffers. False when inactive.</summary>
    internal static bool ClearStains()
    {
        if (_writer == null) return false;
        _writer.Clear();
        _renderer.Upload();
        return true;
    }

    /// <summary>Releases everything, including the GPU buffers.</summary>
    internal static void Shutdown()
    {
        if (_subscribed) Camera.onPreCull = Il2CppSystem.Delegate.Remove(Camera.onPreCull, PreCull)?.Cast<Camera.CameraCallback>();
        _subscribed = false;
        DetachAll();
        _renderer?.Dispose();
        _renderer = null;
        _writer = null;
    }

    private static void Disable(string reason)
    {
        _failed = true;
        RupturePlugin.Log.LogWarning("Procedural environment blood is unavailable; EFT's blood decals are used instead: " + reason);
    }

    private static void OnPreCull(Camera camera)
    {
        if (_renderer == null || camera == null) return;
        if (Cameras.TryGetValue(camera.Pointer, out Attached attached))
        {
            if (attached.Hdr == camera.allowHDR) return;
            Detach(camera, attached);
        }
        else if (!IsEligible(camera)) return;
        Attach(camera);
    }

    /// <summary>EFT's own rule for static decals (<c>DeferredDecalRenderer.CanBeRendered</c>), minus its "has decals" test.</summary>
    internal static bool IsEligible(Camera camera)
    {
        if (!camera.isActiveAndEnabled || camera.actualRenderingPath != RenderingPath.DeferredShading ||
            !EFTHardSettings.Instance.DEFERRED_DECALS_ENABLED) return false;
        ICameraManager manager = CameraManager.Instance;
        return (manager != null && manager.Camera == camera) || camera.CompareTag(OpticCameraTag);
    }

    private static void Attach(Camera camera)
    {
        PruneDestroyedCameras();
        var buffer = new CommandBuffer { name = "Rupture procedural blood" };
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
        Cameras[camera.Pointer] = new Attached(camera, buffer, camera.allowHDR);
    }

    private static void Detach(Camera camera, Attached attached)
    {
        camera.RemoveCommandBuffer(DrawEvent, attached.Buffer);
        attached.Buffer.Release();
        Cameras.Remove(camera.Pointer);
    }

    private static void DetachAll()
    {
        foreach (Attached attached in Cameras.Values)
        {
            if (attached.Camera != null) attached.Camera.RemoveCommandBuffer(DrawEvent, attached.Buffer);
            attached.Buffer.Release();
        }
        Cameras.Clear();
    }

    /// <summary>Scope cameras come and go; drop the buffers of destroyed ones when a camera is added.</summary>
    private static void PruneDestroyedCameras()
    {
        StaleCameras.Clear();
        foreach (KeyValuePair<IntPtr, Attached> entry in Cameras)
        {
            if (entry.Value.Camera != null) continue;
            entry.Value.Buffer.Release();
            StaleCameras.Add(entry.Key);
        }
        for (int index = 0; index < StaleCameras.Count; index++) Cameras.Remove(StaleCameras[index]);
        StaleCameras.Clear();
    }
}
