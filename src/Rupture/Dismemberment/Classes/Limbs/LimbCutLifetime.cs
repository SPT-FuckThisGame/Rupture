using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Rupture.Dismemberment.Classes.Limbs;

internal sealed class LimbCutLifetime : MonoBehaviour
{
	private readonly List<Renderer> _active = new List<Renderer>();
	private readonly List<Renderer> _debug = new List<Renderer>();
	private readonly List<Mesh> _meshes = new List<Mesh>();
	private readonly Dictionary<SkinnedMeshRenderer, Mesh> _originalMeshes = new Dictionary<SkinnedMeshRenderer, Mesh>();
	private readonly Dictionary<LODGroup, LOD[]> _originalLods = new Dictionary<LODGroup, LOD[]>();
	private readonly Dictionary<Renderer, Renderer> _attachmentOwners = new Dictionary<Renderer, Renderer>();

	public LimbCutLifetime(IntPtr pointer) : base(pointer) { }

	internal void Initialize(Renderer[] nativeRenderers)
	{
		var native = new HashSet<Renderer>(nativeRenderers ?? Array.Empty<Renderer>());
		foreach (SkinnedMeshRenderer renderer in native.OfType<SkinnedMeshRenderer>())
			if (renderer != null && !_originalMeshes.ContainsKey(renderer))
				_originalMeshes.Add(renderer, renderer.sharedMesh);
	}

	internal void ReplaceLodAttachments(Renderer native, Renderer[] previous, Renderer[] current)
	{
		if (native == null) return;
		HashSet<Renderer> removed = new HashSet<Renderer>((previous ?? Array.Empty<Renderer>()).Where(item => item != null));
		Renderer[] added = (current ?? Array.Empty<Renderer>()).Where(item => item != null).Distinct().ToArray();
		foreach (Renderer renderer in removed) _attachmentOwners.Remove(renderer);
		foreach (Renderer renderer in added) _attachmentOwners[renderer] = native;

		LODGroup group = native.GetComponentInParent<LODGroup>();
		if (group == null) return;
		LOD[] lods = group.GetLODs();
		if (!_originalLods.ContainsKey(group)) _originalLods.Add(group, CloneLods(lods));
		bool changed = false;
		for (int level = 0; level < lods.Length; level++)
		{
			// LOD holds a reference, so the array hands out a copy of the element: it has to be stored back.
			LOD lod = lods[level];
			Renderer[] existing = Renderers(lod);
			List<Renderer> renderers = existing.Where(renderer => renderer != null && !removed.Contains(renderer)).ToList();
			int nativeIndex = renderers.IndexOf(native);
			if (nativeIndex < 0)
			{
				if (renderers.Count == existing.Length) continue;
			}
			else
				for (int index = 0; index < added.Length; index++)
					if (!renderers.Contains(added[index])) renderers.Insert(nativeIndex + 1 + index, added[index]);
			lod.renderers = renderers.ToArray();
			lods[level] = lod;
			changed = true;
		}
		if (!changed) return;
		group.SetLODs(lods);
		group.RecalculateBounds();
	}

	private static LOD[] CloneLods(LOD[] source)
	{
		LOD[] clone = new LOD[source?.Length ?? 0];
		for (int index = 0; index < clone.Length; index++)
		{
			LOD lod = source[index];
			clone[index] = new LOD(lod.screenRelativeTransitionHeight, Renderers(lod))
			{
				fadeTransitionWidth = lod.fadeTransitionWidth
			};
		}
		return clone;
	}

	private static Renderer[] Renderers(LOD lod)
	{
		var renderers = lod.renderers;
		if (renderers == null) return Array.Empty<Renderer>();
		Renderer[] copy = new Renderer[renderers.Length];
		for (int index = 0; index < copy.Length; index++) copy[index] = renderers[index];
		return copy;
	}

	internal void AddReplacement(Renderer renderer, Mesh mesh)
	{
		if (renderer != null && !_active.Contains(renderer)) _active.Add(renderer);
		TrackMesh(mesh);
	}

	internal void AddDebug(Renderer renderer, Mesh mesh)
	{
		if (renderer != null && !_debug.Contains(renderer)) _debug.Add(renderer);
		TrackMesh(mesh);
	}

	internal void TrackMesh(Mesh mesh)
	{
		if (mesh != null && !_meshes.Contains(mesh)) _meshes.Add(mesh);
	}

	private void LateUpdate()
	{
		foreach (Renderer renderer in _active)
			if (renderer != null)
			{
				bool visible = !_attachmentOwners.TryGetValue(renderer, out Renderer owner) ||
					(owner != null && owner.enabled && !owner.forceRenderingOff);
				renderer.forceRenderingOff = !visible;
				renderer.enabled = visible;
			}
		bool showDebug = RuptureConfiguration.ProceduralLimbCutDebugOverlay?.Value == true;
		foreach (Renderer renderer in _debug)
			if (renderer != null)
			{
				bool visible = showDebug && (!_attachmentOwners.TryGetValue(renderer, out Renderer owner) ||
					(owner != null && owner.enabled && !owner.forceRenderingOff));
				renderer.forceRenderingOff = !visible;
				renderer.enabled = visible;
			}
	}

	private void OnDestroy()
	{
		foreach (KeyValuePair<LODGroup, LOD[]> item in _originalLods)
			if (item.Key != null) { item.Key.SetLODs(item.Value); item.Key.RecalculateBounds(); }
		foreach (KeyValuePair<SkinnedMeshRenderer, Mesh> item in _originalMeshes)
			if (item.Key != null) item.Key.sharedMesh = item.Value;
		foreach (Mesh mesh in _meshes) if (mesh != null) Destroy(mesh);
	}
}

/// <summary>Owns the meshes of one detached gib (its skinned distal meshes and collider proxies) and destroys them with it.</summary>
internal sealed class LimbGibMeshLifetime : MonoBehaviour
{
	private readonly List<Mesh> _meshes = new List<Mesh>();

	public LimbGibMeshLifetime(IntPtr pointer) : base(pointer) { }

	internal void Track(Mesh mesh)
	{
		if (mesh != null) _meshes.Add(mesh);
	}
	private void OnDestroy()
	{
		foreach (Mesh mesh in _meshes) if (mesh != null) Destroy(mesh);
		_meshes.Clear();
	}
}
