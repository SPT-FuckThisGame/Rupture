using System;
using System.Collections.Generic;
using System.Text;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace Rupture.Ragdolls.Classes;

/// <summary>
/// Debug only: names what surrounds a corpse whose joint is pulled apart. A torn joint snaps shut within a few steps and
/// can throw the whole body, so the report is written the first time it is seen, at the build or in a later frame.
/// </summary>
internal static partial class ShadowRagdollWorld
{
	private const float TornJointGap = 0.04f;
	private const int MaximumTornReports = 12;
	private static int _tornReports;
	private static Il2CppReferenceArray<Collider> _tornOverlap;

	private static void ReportTornJoints(ShadowRig rig, string moment)
	{
		if (rig.TornReported || _tornReports >= MaximumTornReports || !RupturePlugin.Log.IsDebugEnabled) return;
		ExternalJointBinding worst = null;
		float worstGap = TornJointGap;
		foreach (ExternalJointBinding binding in rig.ExternalJoints)
			if (MeasureJoint(rig, binding, out float gap, out _, out _) && gap > worstGap) { worstGap = gap; worst = binding; }
		if (worst == null) return;
		rig.TornReported = true;
		_tornReports++;
		try
		{
			var text = new StringBuilder($"RPT torn joint: profile={rig.Corpse?.PlayerProfileID}, moment={moment}, ageMs={(Time.realtimeSinceStartup - rig.StartedAt) * 1000f:F0}, " +
				$"worst={worst.NativeJoint.name}/{worstGap * 1000f:F0}mm, autoAnchor={worst.NativeJoint.autoConfigureConnectedAnchor}.");
			foreach (ExternalJointBinding binding in rig.ExternalJoints)
				if (MeasureJoint(rig, binding, out float gap, out float twist, out float swing))
					text.Append($"\n  joint {binding.NativeJoint.name}: gapMm={gap * 1000f:F1}, twistOverDeg={twist:F1}, swingOverDeg={swing:F1}");
			foreach (ShadowBody body in rig.Bodies)
			{
				if (body.Proxy == null) continue;
				text.Append($"\n  body {DescribeBody(body)}: at={FormatVector(body.Proxy.position)}, moved={Vector3.Distance(body.Proxy.position, body.InitialPosition):F2}m, " +
					$"velocity={FormatVector(body.Proxy.velocity)}, startVelocity={FormatVector(body.NativeVelocity)}");
				AppendPenetrations(rig, body, text);
			}
			RupturePlugin.Log.LogWarning(text.ToString());
			LethalImpulseExperiment.Dump();
		}
		catch (Exception exception) { RupturePlugin.Log.LogWarning("RPT torn joint report failed: " + exception); }
	}

	private static void AppendPenetrations(ShadowRig rig, ShadowBody body, StringBuilder text)
	{
		_tornOverlap ??= new Il2CppReferenceArray<Collider>(64);
		var seen = new HashSet<int>();
		foreach (Collider own in ReferenceEquals(body, rig.WeaponBody) ? body.NativeColliders : body.SimulatedColliders)
		{
			if (own == null || !own.enabled || !own.gameObject.activeInHierarchy) continue;
			Bounds bounds = own.bounds;
			int count = Physics.OverlapSphereNonAlloc(bounds.center, bounds.extents.magnitude, _tornOverlap, ~0, QueryTriggerInteraction.Ignore);
			for (int index = 0; index < count; index++)
			{
				Collider other = _tornOverlap[index];
				if (other == null || !seen.Add(other.GetInstanceID())) continue;
				Rigidbody attached = other.attachedRigidbody;
				bool sameRig = attached != null && rig.BodiesByNative.TryGetValue(attached, out _);
				if (sameRig && attached == body.Native) continue;
				string depth;
				try
				{
					if (!Physics.ComputePenetration(own, own.transform.position, own.transform.rotation, other, other.transform.position,
						other.transform.rotation, out Vector3 direction, out float distance)) continue;
					depth = $"depthMm={distance * 1000f:F0}, push={FormatVector(direction)}";
				}
				catch (Exception exception) { depth = "near, depth unavailable (" + exception.GetType().Name + ")"; }
				string layer = LayerMask.LayerToName(other.gameObject.layer);
				bool environment = ((1 << other.gameObject.layer) & _localEnvironmentMask) != 0;
				text.Append($"\n    {own.name} in {(sameRig ? "own body " : string.Empty)}{other.name} <- {other.transform.parent?.name} <- {other.transform.root.name}: " +
					$"{depth}, type={other.GetType().Name}, layer={layer}, environment={environment}, body={(attached != null ? attached.name : "static")}");
			}
		}
	}
}
