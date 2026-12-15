using UnityEngine;

namespace Rupture.Ragdolls.External;

/// <summary>Joint frame convention shared by the PhysX backend and the diagnostics that measure its limits.</summary>
public static class ExternalJointFrame
{
	/// <summary>
	/// Rotation of a joint's frame in its child body: X along <paramref name="axis"/> (the twist axis) and Y towards
	/// <paramref name="swingAxis"/> projected off the twist axis, matching Unity's CharacterJoint layout.
	/// </summary>
	public static Quaternion ChildRotation(Vector3 axis, Vector3 swingAxis)
	{
		if (axis.sqrMagnitude < 0.000001f) axis = Vector3.right;
		Quaternion align = Quaternion.FromToRotation(Vector3.right, axis.normalized);
		Vector3 expectedSwing = align * Vector3.up;
		Vector3 projected = Vector3.ProjectOnPlane(swingAxis, axis).normalized;
		if (projected.sqrMagnitude < 0.000001f) return align;
		return Quaternion.AngleAxis(Vector3.SignedAngle(expectedSwing, projected, axis), axis) * align;
	}
}
