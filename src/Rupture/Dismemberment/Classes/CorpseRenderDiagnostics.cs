using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using UnityEngine;

namespace Rupture.Dismemberment.Classes;

/// <summary>
/// Console diagnostics for bodies whose skinned meshes stop drawing. Covers the bodies in view (cut or not), because
/// the body renderers keep EFT's fixed culling box and a ragdolled pose can leave it.
/// </summary>
internal static class CorpseRenderDiagnostics
{
	private const int BodyLimit = 3;

	/// <summary><c>RPTCorpseRenderDump</c>: read-only log of renderer, culling-box, bone and LOD state.</summary>
	internal static void Dump() => Run("dump", null);

	/// <summary><c>RPTCorpseBoundsTest</c>: dumps, then lets Unity fit the culling box to the pose. A body that reappears was box-culled.</summary>
	internal static void TestBounds() => Run("bounds test (updateWhenOffscreen=true)", skin => skin.updateWhenOffscreen = true);

	/// <summary><c>RPTCorpseOcclusionTest</c>: dumps, then exempts the renderers from occlusion culling. A body that reappears was occlusion-culled.</summary>
	internal static void TestOcclusion() => Run("occlusion test (allowOcclusionWhenDynamic=false)", skin => skin.allowOcclusionWhenDynamic = false);

	private static void Run(string label, Action<SkinnedMeshRenderer> apply)
	{
		Camera camera = CameraManager.Instance != null ? CameraManager.Instance.Camera : Camera.main;
		if (camera == null)
		{
			Log($"{label}: no active camera.");
			return;
		}
		Player self = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
		PlayerBody ownLivingBody = self != null && self.HealthController.IsAlive ? self.PlayerBody : null;
		Vector3 eye = camera.transform.position;
		Plane[] frustum = GeometryUtility.CalculateFrustumPlanes(camera);
		var bodies = UnityEngine.Object.FindObjectsOfType<PlayerBody>()
			.Where(body => body != ownLivingBody && body.BodySkins != null)
			.Select(body => (body, renderers: CollectRenderers(body)))
			.Where(entry => entry.renderers.Count > 0)
			.Select(entry => (entry.body, entry.renderers,
				onScreen: entry.renderers.OfType<SkinnedMeshRenderer>().Any(skin => skin.bones.Any(bone => bone != null && OnScreen(camera, bone.position))),
				corpse: entry.body.GetComponentInParent<EFT.Interactive.Corpse>() != null,
				distance: Vector3.Distance(eye, Anchor(entry.body, entry.renderers))))
			.OrderBy(entry => entry.onScreen ? 0 : 1).ThenBy(entry => entry.corpse ? 0 : 1).ThenBy(entry => entry.distance)
			.Take(BodyLimit)
			.ToList();
		Log($"{label}: camera='{camera.name}', position={eye}, fov={camera.fieldOfView:F1}, occlusionCulling={camera.useOcclusionCulling}, " +
			$"cullingMask=0x{camera.cullingMask:X8}, lodBias={QualitySettings.lodBias:F3}, maximumLodLevel={QualitySettings.maximumLODLevel}, bodies={bodies.Count}.");
		foreach (var entry in bodies)
		{
			Log($"{label}: body='{entry.body.name}', corpse={entry.corpse}, onScreen={entry.onScreen}, distance={entry.distance:F2}m.");
			foreach (Renderer renderer in entry.renderers) LogRenderer(renderer, camera, frustum);
			// Grouped by instance id: two wrappers of one LODGroup are not equal.
			foreach (var groups in entry.renderers.Select(renderer => renderer.GetComponentInParent<LODGroup>()).Where(group => group != null)
				.GroupBy(group => group.GetInstanceID()))
				LogLodGroup(groups.First(), camera);
			if (apply == null) continue;
			foreach (SkinnedMeshRenderer skin in entry.renderers.OfType<SkinnedMeshRenderer>()) apply(skin);
		}
	}

	/// <summary>The body's clothing and head renderers plus everything sharing their LOD groups (sever sockets, fractures).</summary>
	private static List<Renderer> CollectRenderers(PlayerBody body)
	{
		// Keyed by instance id: two wrappers of one renderer are not equal.
		var renderers = new Dictionary<int, Renderer>();
		foreach (var skin in body.BodySkins.Values)
		{
			var own = skin?.GetRenderers();
			if (own == null) continue;
			foreach (Renderer renderer in own)
			{
				if (renderer == null) continue;
				renderers[renderer.GetInstanceID()] = renderer;
				LODGroup group = renderer.GetComponentInParent<LODGroup>();
				if (group == null) continue;
				foreach (LOD lod in group.GetLODs())
					foreach (Renderer member in lod.renderers)
						if (member != null) renderers[member.GetInstanceID()] = member;
			}
		}
		return renderers.Values.ToList();
	}

	private static Vector3 Anchor(PlayerBody body, List<Renderer> renderers)
	{
		Transform root = renderers.OfType<SkinnedMeshRenderer>().Select(skin => skin.rootBone).FirstOrDefault(bone => bone != null);
		return root != null ? root.position : body.transform.position;
	}

	private static bool OnScreen(Camera camera, Vector3 world)
	{
		Vector3 point = camera.WorldToViewportPoint(world);
		return point.z > 0f && point.x >= 0f && point.x <= 1f && point.y >= 0f && point.y <= 1f;
	}

	private static void LogRenderer(Renderer renderer, Camera camera, Plane[] frustum)
	{
		Bounds bounds = renderer.bounds;
		string skinning = string.Empty;
		if (renderer is SkinnedMeshRenderer skinned)
		{
			Transform root = skinned.rootBone != null ? skinned.rootBone : skinned.transform;
			Bounds box = skinned.localBounds;
			int missing = 0, invalid = 0, onScreen = 0, outside = 0;
			float farthest = 0f;
			foreach (Transform bone in skinned.bones)
			{
				if (bone == null) { missing++; continue; }
				Vector3 world = bone.position;
				if (!IsFinite(world)) { invalid++; continue; }
				if (OnScreen(camera, world)) onScreen++;
				float distance = Mathf.Sqrt(box.SqrDistance(root.InverseTransformPoint(world)));
				if (distance <= 0f) continue;
				outside++;
				farthest = Mathf.Max(farthest, distance);
			}
			Mesh mesh = skinned.sharedMesh;
			skinning = $", mesh='{(mesh != null ? mesh.name : "null")}', vertices={(mesh != null ? mesh.vertexCount : 0)}, " +
				$"rootBone='{root.name}', localBounds={box}, updateWhenOffscreen={skinned.updateWhenOffscreen}, bones={skinned.bones.Length}, " +
				$"missingBones={missing}, nonFiniteBones={invalid}, bonesOnScreen={onScreen}, bonesOutsideBox={outside}, farthestOutside={farthest:F2}m";
		}
		Log($"  renderer '{renderer.name}': enabled={renderer.enabled}, forceRenderingOff={renderer.forceRenderingOff}, " +
			$"activeInHierarchy={renderer.gameObject.activeInHierarchy}, isVisible={renderer.isVisible}, " +
			$"boundsInFrustum={GeometryUtility.TestPlanesAABB(frustum, bounds)}, layer={renderer.gameObject.layer}, shadows={renderer.shadowCastingMode}, " +
			$"occlusionWhenDynamic={renderer.allowOcclusionWhenDynamic}, bounds={bounds}, " +
			$"materials=[{string.Join(",", renderer.sharedMaterials.Select(material => material == null ? "null" : $"{material.shader?.name}/q{material.renderQueue}"))}]{skinning}.");
	}

	private static bool IsFinite(Vector3 value) =>
		!float.IsNaN(value.x) && !float.IsInfinity(value.x) && !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
		!float.IsNaN(value.z) && !float.IsInfinity(value.z);

	/// <summary>Logs the LOD Unity selects from this camera (perspective formula, lodBias applied).</summary>
	private static void LogLodGroup(LODGroup group, Camera camera)
	{
		LOD[] lods = group.GetLODs();
		Vector3 scale = group.transform.lossyScale;
		float worldSize = group.size * Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
		float distance = Vector3.Distance(camera.transform.position, group.transform.TransformPoint(group.localReferencePoint));
		float relativeHeight = distance <= 0f ? float.PositiveInfinity
			: worldSize * 0.5f * QualitySettings.lodBias / (distance * Mathf.Tan(Mathf.Deg2Rad * camera.fieldOfView * 0.5f));
		int selected = Array.FindIndex(lods, lod => relativeHeight >= lod.screenRelativeTransitionHeight);
		string levels = string.Join(" ", lods.Select((lod, index) => $"LOD{index}>={lod.screenRelativeTransitionHeight:F3}:" +
			$"[{string.Join(",", lod.renderers.Select(renderer => renderer == null ? "null" : renderer.name))}]"));
		Log($"  lodGroup '{group.name}': enabled={group.enabled}, size={group.size:F3}, distance={distance:F2}m, " +
			$"relativeHeight={relativeHeight:F4}, selected={(selected < 0 ? "culled" : "LOD" + selected)}, levels={levels}.");
	}

	private static void Log(string message) => RupturePlugin.Log.Initialization("RPT corpse render: " + message);
}
