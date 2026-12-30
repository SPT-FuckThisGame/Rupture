using System;
using System.Diagnostics;
using EFT;
using Rupture.Dismemberment.Classes.Packets;
using UnityEngine;

namespace Rupture.Dismemberment.Classes.HeadWounds;

/// <summary>
/// Runs the first head wound of the process on a throwaway head far below the world, one stage per call, so the first
/// headshot finds everything compiled and initialised. Pre-JIT only compiles Rupture's own methods; the first use of
/// each engine call, injected component and coroutine still cost 12-13 ms inside the first Commit.
/// The stages are the production ones. The replacement is switched off in the frame that enables it and never drawn.
/// </summary>
internal static partial class HeadWoundSystem
{
    private enum WarmStage { Rig, Component, Coroutine, Wound, Done }

    private const string WarmKey = "rupture-warmup";
    private const int WarmLongitudes = 32, WarmLatitudes = 16;
    private static readonly Vector3 WarmRadii = new Vector3(0.09f, 0.12f, 0.105f);

    private static WarmStage _warmStage;
    private static bool _warmFailed;
    private static GameObject _warmHost;
    private static Mesh _warmMesh;
    private static HeadWoundLifetime _warmLifetime;
    private static WoundWorkItem _warmWork;

    /// <summary>True once every stage ran, or after one threw: a failure is deterministic and not retried this process.</summary>
    internal static bool WoundWarmupFinished => _warmStage == WarmStage.Done || _warmFailed;

    /// <summary>
    /// Runs the next stage. <paramref name="body"/> is any living body, only read, or null. Returns true when the warmup
    /// is complete. A stage that fails releases the rig and throws.
    /// </summary>
    internal static bool StepWoundWarmup(PlayerBody body, Material material)
    {
        if (WoundWarmupFinished) return true;
        long started = Stopwatch.GetTimestamp();
        WarmStage stage = _warmStage;
        try
        {
            switch (stage)
            {
            case WarmStage.Rig: BuildWarmRig(body, material); break;
            case WarmStage.Component: BuildWarmLifetime(); break;
            case WarmStage.Coroutine: _warmLifetime.QueueBloodDecals(Vector3.zero, Vector3.zero, Vector3.forward, false); break;
            default:
                if (!StepWarmWound()) return false;
                break;
            }
        }
        catch
        {
            ReleaseWarmup();
            _warmFailed = true;
            throw;
        }
        if (RupturePlugin.Log.IsDebugEnabled && stage != WarmStage.Wound)
            RupturePlugin.Log.LogInfo($"RPT head wound warmup: stage={stage}, ms={(Stopwatch.GetTimestamp() - started) * 1000d / Stopwatch.Frequency:F3}.");
        _warmStage = stage + 1;
        if (_warmStage != WarmStage.Done) return false;
        ReleaseWarmup();
        return true;
    }

    /// <summary>Drops a half-built rig when the raid ends between stages; the next raid starts over.</summary>
    internal static void AbortWoundWarmup()
    {
        if (WoundWarmupFinished) return;
        ReleaseWarmup();
        _warmStage = WarmStage.Rig;
    }

    private static bool StepWarmWound()
    {
        HeadBuild build = _warmWork.Build;
        HeadStage stage = build.Stage;
        if (stage == HeadStage.WaitForGeometry && !build.Job.Completed) return false;
        long started = Stopwatch.GetTimestamp();
        ApplyResult result = RunHeadStage(_warmWork, WarmKey, _warmWork.State, out string failure);
        long ticks = Stopwatch.GetTimestamp() - started;
        _warmWork.StageTicks[(int)stage] += ticks;
        _warmWork.StageMaxTicks[(int)stage] = Math.Max(_warmWork.StageMaxTicks[(int)stage], ticks);
        _warmWork.StageCalls[(int)stage]++;
        if (result == ApplyResult.Rejected) throw new InvalidOperationException(failure);
        if (result != ApplyResult.Applied) return false;
        LogHeadStages(_warmWork, result, null);
        return true;
    }

    private static void BuildWarmRig(PlayerBody body, Material material)
    {
        // The first read of a body's head skin is part of the first wound's Select stage.
        if (body != null) TryGetHeadRenderers(body, out _);
        _warmHost = new GameObject("RPT head wound warmup") { hideFlags = HideFlags.HideAndDontSave };
        // Far below any map so no camera, shadow cascade or probe ever sees it.
        _warmHost.transform.position = new Vector3(0f, -10000f, 0f);
        Transform head = WarmChild("head");
        var surface = WarmChild("head_LOD0").gameObject.AddComponent<SkinnedMeshRenderer>();
        surface.enabled = false;
        surface.bones = new[] { head };
        surface.rootBone = head;
        surface.sharedMesh = _warmMesh = BuildWarmHead();
        surface.sharedMaterial = material;
        var state = new CorpseWounds();
        var build = new HeadBuild { State = state, Head = head, VisualRoot = _warmHost.transform,
            HeadRenderers = new Renderer[] { surface }, WoundMaterial = material };
        SelectHeadSources(build);
        _warmWork = new WoundWorkItem
        {
            State = state, Build = build, QueuedAt = Time.realtimeSinceStartup,
            // Lethal: the wound of a kill starts no blood stream of its own, so the warmup never emits blood.
            Packet = new HeadWoundData { ProfileId = WarmKey, PlayerId = -1, WoundOrdinal = 1, IsLethal = true,
                EntryLocal = new Vector3(WarmRadii.x, 0f, 0f), DirectionLocal = Vector3.left,
                EntryRadius = 0.006f, ExitRadius = 0.015f, ConeDepth = HeadWoundBallistics.DefaultConeDepth, IrregularitySeed = 1u }
        };
    }

    private static void BuildWarmLifetime()
    {
        GameObject host = WarmChild("lifetime").gameObject;
        host.SetActive(false);
        _warmLifetime = host.AddComponent<HeadWoundLifetime>();
        _warmLifetime.Initialize(null, null, null, null, null);
        host.SetActive(true);
    }

    private static Transform WarmChild(string name)
    {
        Transform child = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave }.transform;
        child.SetParent(_warmHost.transform, false);
        return child;
    }

    /// <summary>A closed ellipsoid of head size, skinned to one bone.</summary>
    private static Mesh BuildWarmHead()
    {
        const int columns = WarmLongitudes + 1, count = columns * (WarmLatitudes + 1);
        var vertices = new Vector3[count];
        var normals = new Vector3[count];
        var tangents = new Vector4[count];
        var uv = new Vector2[count];
        var weights = new BoneWeight[count];
        var triangles = new int[WarmLongitudes * (WarmLatitudes - 1) * 6];
        int triangle = 0;
        for (int y = 0; y <= WarmLatitudes; y++)
        for (int x = 0; x <= WarmLongitudes; x++)
        {
            int index = y * columns + x;
            float polar = Mathf.PI * y / WarmLatitudes, around = 2f * Mathf.PI * x / WarmLongitudes;
            var unit = new Vector3(Mathf.Sin(polar) * Mathf.Cos(around), Mathf.Cos(polar), Mathf.Sin(polar) * Mathf.Sin(around));
            vertices[index] = Vector3.Scale(unit, WarmRadii);
            normals[index] = new Vector3(unit.x / WarmRadii.x, unit.y / WarmRadii.y, unit.z / WarmRadii.z).normalized;
            tangents[index] = new Vector4(-Mathf.Sin(around), 0f, Mathf.Cos(around), 1f);
            uv[index] = new Vector2(x / (float)WarmLongitudes, y / (float)WarmLatitudes);
            weights[index] = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
            if (y == WarmLatitudes || x == WarmLongitudes) continue;
            // The pole rows have one triangle per column; the other half of the quad has no area.
            if (y > 0)
            {
                triangles[triangle++] = index;
                triangles[triangle++] = index + 1;
                triangles[triangle++] = index + columns + 1;
            }
            if (y < WarmLatitudes - 1)
            {
                triangles[triangle++] = index;
                triangles[triangle++] = index + columns + 1;
                triangles[triangle++] = index + columns;
            }
        }
        return new Mesh
        {
            name = "RPT head wound warmup",
            hideFlags = HideFlags.HideAndDontSave,
            vertices = vertices,
            normals = normals,
            tangents = tangents,
            uv = uv,
            boneWeights = weights,
            bindposes = new[] { Matrix4x4.identity },
            triangles = triangles
        };
    }

    private static void ReleaseWarmup()
    {
        ReleaseBuild(_warmWork);
        if (_warmHost != null)
        {
            // Destroy takes effect at the end of the frame; the committed replacement must not be drawn until then.
            _warmHost.SetActive(false);
            UnityEngine.Object.Destroy(_warmHost);
        }
        if (_warmMesh != null) UnityEngine.Object.Destroy(_warmMesh);
        _warmWork = null;
        _warmHost = null;
        _warmMesh = null;
        _warmLifetime = null;
    }
}
