#if UNITY_EDITOR
using Rupture.Dismemberment.Classes.BloodStreams;
using UnityEditor;
using UnityEngine;

namespace Rupture.UnityPreview.BloodStreams
{
/// <summary>
/// Tools > Rupture > Procedural Blood Fixture: builds the fixture scene, scrubs and
/// plays the blood clock, toggles thermal vision, frames the fixture views, and places
/// the selected stain kind with Shift+click in the scene view.
/// </summary>
public sealed class ProceduralBloodWindow : EditorWindow
{
    private const float MaximumTime = 900f;
    private bool _playing;
    private float _speed = 1f;
    private double _lastTick;
    private bool _spawnOnClick = true;
    private int _spawnKind;
    private float _splatRadius = 0.04f;
    private float _splatVolume = 0.5f;
    private float _poolRadius = 0.4f;
    private float _poolGrowth = 20f;
    private float _spatterExtent = 0.4f;
    private static readonly string[] Kinds = { "Splat", "Pool", "Spatter" };
    private uint _nextSeed = 1000;

    [MenuItem("Tools/Rupture/Procedural Blood Fixture")]
    private static void Open()
    {
        GetWindow<ProceduralBloodWindow>("Procedural Blood");
    }

    private void OnEnable()
    {
        SceneView.duringSceneGui += OnSceneGui;
        EditorApplication.update += Tick;
        _lastTick = EditorApplication.timeSinceStartup;
    }

    private void OnDisable()
    {
        SceneView.duringSceneGui -= OnSceneGui;
        EditorApplication.update -= Tick;
    }

    private static ProceduralBloodPreview FindPreview()
    {
        return FindObjectOfType<ProceduralBloodPreview>();
    }

    private void OnGUI()
    {
        ProceduralBloodPreview preview = FindPreview();
        if (GUILayout.Button("Build fixture scene with scenario"))
        {
            ProceduralBloodScene.Build();
            preview = FindPreview();
            ProceduralBloodScene.Populate(preview.Renderer);
            preview.BloodTime = 30f;
            RepaintViews();
        }
        if (preview == null || preview.Renderer == null)
        {
            EditorGUILayout.HelpBox("No fixture in the open scene.", MessageType.Info);
            return;
        }

        EditorGUILayout.LabelField("Stains", preview.Renderer.Count + " / " + preview.Renderer.Capacity);
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Reload scenario")) ProceduralBloodScene.Populate(preview.Renderer);
            if (GUILayout.Button("Clear")) preview.Renderer.Clear();
        }

        EditorGUILayout.Space();
        EditorGUI.BeginChangeCheck();
        preview.BloodTime = EditorGUILayout.Slider("Time (s)", preview.BloodTime, -1f, MaximumTime);
        using (new EditorGUILayout.HorizontalScope())
        {
            _playing = GUILayout.Toggle(_playing, _playing ? "Pause" : "Play", "Button");
            _speed = EditorGUILayout.Slider(_speed, 0.1f, 30f);
        }
        preview.DryTime = EditorGUILayout.Slider("Dry time (s)", preview.DryTime, 10f, 900f);
        preview.ThermalVision = EditorGUILayout.Toggle("Thermal vision", preview.ThermalVision);
        preview.RainTime = EditorGUILayout.Slider("Rain since spawn (s)", preview.RainTime, 0f, 300f);
        preview.SurfaceWetness = EditorGUILayout.Slider("Surface wetness", preview.SurfaceWetness, 0f, 1f);
        if (EditorGUI.EndChangeCheck()) RepaintViews();

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Views", EditorStyles.boldLabel);
        using (new EditorGUILayout.HorizontalScope())
        {
            for (int i = 0; i < ProceduralBloodScene.Views.Length; i++)
            {
                if (i == 4)
                {
                    EditorGUILayout.EndHorizontal();
                    EditorGUILayout.BeginHorizontal();
                }
                if (GUILayout.Button(ProceduralBloodScene.Views[i].Name)) FrameView(ProceduralBloodScene.Views[i]);
            }
        }

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Spawn (scene view)", EditorStyles.boldLabel);
        _spawnOnClick = EditorGUILayout.Toggle("Shift+click places", _spawnOnClick);
        _spawnKind = EditorGUILayout.Popup("Kind", _spawnKind, Kinds);
        _splatRadius = EditorGUILayout.Slider("Splat radius (m)", _splatRadius, 0.005f, 0.15f);
        _splatVolume = EditorGUILayout.Slider("Splat/spatter volume", _splatVolume, 0f, 1f);
        _poolRadius = EditorGUILayout.Slider("Pool radius (m)", _poolRadius, 0.1f, 1.2f);
        _poolGrowth = EditorGUILayout.Slider("Pool growth (s)", _poolGrowth, 1f, 120f);
        _spatterExtent = EditorGUILayout.Slider("Spatter extent (m)", _spatterExtent, 0.1f, 1f);
    }

    private void Tick()
    {
        double now = EditorApplication.timeSinceStartup;
        float delta = (float)(now - _lastTick);
        _lastTick = now;
        if (!_playing) return;
        ProceduralBloodPreview preview = FindPreview();
        if (preview == null) return;
        preview.BloodTime = Mathf.Min(MaximumTime, preview.BloodTime + delta * _speed);
        if (preview.BloodTime >= MaximumTime) _playing = false;
        RepaintViews();
        Repaint();
    }

    private void OnSceneGui(SceneView view)
    {
        Event current = Event.current;
        if (!_spawnOnClick || current.type != EventType.MouseDown || current.button != 0 || !current.shift) return;
        ProceduralBloodPreview preview = FindPreview();
        if (preview == null || preview.Renderer == null) return;
        Ray ray = HandleUtility.GUIPointToWorldRay(current.mousePosition);
        if (!Physics.Raycast(ray, out RaycastHit hit, 200f)) return;
        // A grazing hit stretches the stain: elongation = 1 / sin(incidence).
        float stretch = 1f / Mathf.Max(0.2f, Mathf.Abs(Vector3.Dot(ray.direction, hit.normal)));
        BloodSplat splat = _spawnKind switch
        {
            1 => ProceduralBloodScene.Pool(hit.point, hit.normal, ray.direction, _poolRadius, preview.BloodTime, _poolGrowth, _nextSeed++),
            2 => ProceduralBloodScene.Spatter(hit.point, hit.normal, ray.direction, _spatterExtent, stretch, _splatVolume, preview.BloodTime, _nextSeed++),
            _ => ProceduralBloodScene.Splat(hit.point, hit.normal, ray.direction, _splatRadius, stretch, _splatVolume, preview.BloodTime, _nextSeed++),
        };
        preview.Renderer.Add(splat);
        current.Use();
        RepaintViews();
    }

    private static void FrameView(in ProceduralBloodScene.View view)
    {
        SceneView sceneView = SceneView.lastActiveSceneView;
        if (sceneView == null) return;
        sceneView.LookAt(view.Target, Quaternion.LookRotation(view.Target - view.Position), Vector3.Distance(view.Position, view.Target) * 0.6f);
        Camera fixtureCamera = FindPreview()?.GetComponentInChildren<Camera>();
        if (fixtureCamera != null) ProceduralBloodScene.Frame(fixtureCamera, view);
        RepaintViews();
    }

    private static void RepaintViews()
    {
        UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
    }
}
}
#endif
