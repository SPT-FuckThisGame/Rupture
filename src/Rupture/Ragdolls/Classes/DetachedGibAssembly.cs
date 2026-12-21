using UnityEngine;
using Rupture.Ragdolls.External;

namespace Rupture.Ragdolls.Classes;

/// <summary>One rigid segment of a procedural gib: its parked Unity shell and the convex shapes its external actor is built from.</summary>
internal sealed class DetachedGibSegment
{
	/// <summary>Kinematic presentation shell on the segment's cloned bone; its transform is what the external body drives.</summary>
	internal Rigidbody Body;
	/// <summary>Convex proxies in the shell's local frame, one per query collider under it.</summary>
	internal ExternalTransientConvexShape[] Shapes;
}

/// <summary>
/// Bodies of one procedural gib and the knee or elbow joint between them. Segment 0 is the cut-side segment; a proximal cut
/// adds the lower segment as segment 1, whose <see cref="Joint"/> connects it to segment 0.
/// </summary>
internal sealed class DetachedGibAssembly
{
	internal DetachedGibSegment[] Segments;
	/// <summary>Knee/elbow joint on segment 1's shell, connected to segment 0's; null for a one-body gib.</summary>
	internal CharacterJoint Joint;
	/// <summary>The native bones the joint mirrors (calf/forearm and thigh/upperarm), which name its anatomical limits.</summary>
	internal Transform NativeChildBone;
	internal Transform NativeParentBone;

	/// <summary>Whether every segment has a shell and shapes, and a multi-body gib has its joint.</summary>
	internal bool IsComplete
	{
		get
		{
			if (Segments == null || Segments.Length == 0 || Segments.Length > 2 || Segments.Length == 2 && Joint == null) return false;
			foreach (DetachedGibSegment segment in Segments)
				if (segment?.Body == null || segment.Shapes == null || segment.Shapes.Length == 0) return false;
			return true;
		}
	}

	/// <summary>The knee/elbow's anatomical limits (<see cref="HumanJointAnatomy"/>), named by the native bones it mirrors.</summary>
	internal bool TryGetJointLimits(out AnatomicalJointLimits limits)
	{
		limits = default;
		return Joint != null && NativeChildBone != null && NativeParentBone != null &&
			HumanJointAnatomy.TryGet(NativeChildBone.name, NativeParentBone.name, out limits);
	}

	/// <summary>
	/// Re-seats the Unity <see cref="Joint"/> so its limits are centred on <paramref name="reference"/> (segment 1's rotation in
	/// segment 0's frame) instead of the cut pose, for when the shells are restored to Unity physics.
	/// Unity captures the joint frame when <c>connectedBody</c> is assigned, so segment 1 is turned to the reference about its
	/// own pivot for that assignment and then put back. The explicit connected anchor, computed from the real pose, is untouched.
	/// </summary>
	internal void CentreUnityJointOn(Quaternion reference)
	{
		Rigidbody upper = Segments[0].Body;
		Rigidbody lower = Segments[1].Body;
		Transform lowerTransform = lower.transform;
		Quaternion actual = lowerTransform.rotation;
		Quaternion centred = upper.transform.rotation * reference;
		lowerTransform.rotation = centred;
		lower.rotation = centred;
		Joint.connectedBody = null;
		Joint.connectedBody = upper;
		lowerTransform.rotation = actual;
		lower.rotation = actual;
	}

	/// <summary>Mass-weighted centre of mass of every segment shell.</summary>
	internal Vector3 CombinedCenterOfMass()
	{
		Vector3 sum = Vector3.zero;
		float mass = 0f;
		foreach (DetachedGibSegment segment in Segments)
		{
			float bodyMass = Mathf.Max(0.0001f, segment.Body.mass);
			sum += segment.Body.worldCenterOfMass * bodyMass;
			mass += bodyMass;
		}
		return sum / mass;
	}

	/// <summary>
	/// Velocity of a point moving with the whole gib as one rigid body: the shared <paramref name="linear"/> launch plus
	/// <paramref name="angular"/> × r about <paramref name="center"/>, capped at <paramref name="maximumSpeed"/>.
	/// </summary>
	internal static Vector3 RigidPointVelocity(Vector3 linear, Vector3 angular, Vector3 center, Vector3 point, float maximumSpeed) =>
		Vector3.ClampMagnitude(linear + Vector3.Cross(angular, point - center), maximumSpeed);
}
