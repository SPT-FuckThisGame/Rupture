using System.Collections.Generic;
using System.Linq;
using EFT.CameraControl;
using UnityEngine;

namespace Rupture.Dismemberment.Classes.Limbs;

internal static partial class LimbDismembermentSystem
{
	private const int RenderDumpCorpseLimit = 3;

	/// <summary>
	/// Console command <c>RPTLimbRenderDump</c>: logs the render state of the cut bodies nearest to the active camera
	/// (renderer flags, culling inputs, meshes and the LOD selection Unity would make), so a body that stops drawing
	/// can be attributed when it is on screen. Read-only; never changes renderer, LOD or mesh state.
	/// </summary>
	internal static void LogRenderDump()
	{
		Camera camera = CameraManager.Instance != null ? CameraManager.Instance.Camera : Camera.main;
		if (camera == null)
		{
			RupturePlugin.Log.Initialization("RPT limb render dump: no active camera.");
			return;
		}
		Vector3 eye = camera.transform.position;
		float lodBias = QualitySettings.lodBias;
		RupturePlugin.Log.Initialization($"RPT limb render dump: camera='{camera.name}', position={eye}, fov={camera.fieldOfView:F1}, " +
			$"cullingMask=0x{camera.cullingMask:X8}, occlusionCulling={camera.useOcclusionCulling}, lodBias={lodBias:F3}, " +
			$"maximumLodLevel={QualitySettings.maximumLODLevel}, cutBodies={States.Count}.");
		Plane[] frustum = GeometryUtility.CalculateFrustumPlanes(camera);
		List<KeyValuePair<float, CutState>> nearest = new List<KeyValuePair<float, CutState>>();
		foreach (CutState state in States.Values)
		{
			if (state?.Lifetime == null || state.Cuts.Count == 0) continue;
			SkinnedMeshRenderer anchor = state.Sources.Select(source => source?.Native).FirstOrDefault(native => native != null);
			if (anchor == null) continue;
			Vector3 position = anchor.rootBone != null ? anchor.rootBone.position : anchor.transform.position;
			nearest.Add(new KeyValuePair<float, CutState>(Vector3.Distance(eye, position), state));
		}
		foreach (KeyValuePair<float, CutState> entry in nearest.OrderBy(entry => entry.Key).Take(RenderDumpCorpseLimit))
			LogCutStateRender(entry.Value, entry.Key, camera, frustum, lodBias);
	}

	private static void LogCutStateRender(CutState state, float distance, Camera camera, Plane[] frustum, float lodBias)
	{
		RupturePlugin.Log.Initialization($"RPT limb render dump: body='{state.Key}', distance={distance:F2}m, " +
			$"severed=[{string.Join(",", state.Severed)}], cuts={state.Cuts.Count}.");
		HashSet<LODGroup> groups = new HashSet<LODGroup>();
		foreach (Renderer renderer in state.NativeRenderers)
		{
			if (renderer == null) continue;
			SourceRendererState source = state.Sources.FirstOrDefault(item => item?.Native == renderer);
			LogRendererState("native", renderer, source, camera, frustum);
			if (source?.SocketRenderer != null) LogRendererState("socket", source.SocketRenderer, null, camera, frustum);
			LODGroup group = renderer.GetComponentInParent<LODGroup>();
			if (group != null) groups.Add(group);
		}
		foreach (LODGroup group in groups) LogLodGroupState(group, camera, lodBias);
	}

	private static void LogRendererState(string role, Renderer renderer, SourceRendererState source, Camera camera, Plane[] frustum)
	{
		Bounds bounds = renderer.bounds;
		string mesh = "none";
		string skin = string.Empty;
		if (renderer is SkinnedMeshRenderer skinned)
		{
			Mesh shared = skinned.sharedMesh;
			if (shared != null)
			{
				string origin = source == null ? "n/a" : shared == source.BodyMesh ? "cut" : shared == source.ImmutableMesh ? "original" : "foreign";
				mesh = $"'{shared.name}' ({origin}, vertices={shared.vertexCount}, triangles={CountTriangles(shared)}, " +
					$"submeshes={shared.subMeshCount}, bindposes={shared.bindposes.Length})";
			}
			skin = $", bones={skinned.bones?.Length ?? 0}, nullBones={skinned.bones?.Count(bone => bone == null) ?? 0}, " +
				$"rootBone='{(skinned.rootBone != null ? skinned.rootBone.name : "null")}', " +
				$"rootPosition={(skinned.rootBone != null ? skinned.rootBone.position : Vector3.zero)}, " +
				$"localBounds={skinned.localBounds}, updateWhenOffscreen={skinned.updateWhenOffscreen}";
		}
		int layer = renderer.gameObject.layer;
		Material[] materials = renderer.sharedMaterials;
		RupturePlugin.Log.Initialization($"RPT limb render dump:   {role} '{renderer.name}' lod={(source != null ? source.LodLevel.ToString() : "-")}: " +
			$"enabled={renderer.enabled}, forceRenderingOff={renderer.forceRenderingOff}, activeInHierarchy={renderer.gameObject.activeInHierarchy}, " +
			$"isVisible={renderer.isVisible}, inFrustum={GeometryUtility.TestPlanesAABB(frustum, bounds)}, layer={layer}, " +
			$"cameraSeesLayer={(camera.cullingMask & (1 << layer)) != 0}, shadows={renderer.shadowCastingMode}, " +
			$"occlusionWhenDynamic={renderer.allowOcclusionWhenDynamic}, bounds={bounds}, " +
			$"materials=[{string.Join(",", materials.Select(material => material == null ? "null" : $"{material.shader?.name}/q{material.renderQueue}"))}], " +
			$"mesh={mesh}{skin}.");
	}

	/// <summary>Logs the group's reference frame and the LOD Unity selects from this camera (perspective formula, lodBias applied).</summary>
	private static void LogLodGroupState(LODGroup group, Camera camera, float lodBias)
	{
		LOD[] lods = group.GetLODs();
		Transform transform = group.transform;
		Vector3 reference = transform.TransformPoint(group.localReferencePoint);
		Vector3 scale = transform.lossyScale;
		float worldSize = group.size * Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
		float distance = Vector3.Distance(camera.transform.position, reference);
		float halfAngle = Mathf.Tan(Mathf.Deg2Rad * camera.fieldOfView * 0.5f);
		float relativeHeight = distance <= 0f ? float.PositiveInfinity : worldSize * 0.5f * lodBias / (distance * halfAngle);
		int selected = -1;
		for (int index = 0; index < lods.Length; index++)
			if (relativeHeight >= lods[index].screenRelativeTransitionHeight)
			{
				selected = index;
				break;
			}
		string levels = string.Join(" ", lods.Select((lod, index) => $"LOD{index}>={lod.screenRelativeTransitionHeight:F3}:" +
			$"[{string.Join(",", (lod.renderers ?? new Renderer[0]).Select(renderer => renderer == null ? "null" : renderer.name))}]"));
		RupturePlugin.Log.Initialization($"RPT limb render dump:   lodGroup '{group.name}': enabled={group.enabled}, " +
			$"activeInHierarchy={group.gameObject.activeInHierarchy}, size={group.size:F3}, worldSize={worldSize:F3}, reference={reference}, " +
			$"referenceDistance={distance:F2}m, relativeHeight={relativeHeight:F4}, selected={(selected < 0 ? "culled" : "LOD" + selected)}, " +
			$"fadeMode={group.fadeMode}, levels={levels}.");
	}
}
