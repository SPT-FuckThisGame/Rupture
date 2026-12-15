using System;
using System.Numerics;

namespace Rupture.Ragdolls.Classes;

/// <summary>
/// How far a D6 joint sits outside its angular limits, measured the way PhysX measures them: the connected frame in the
/// child frame, split into twist about the frame's X axis and a swing checked against the elliptical cone in
/// tan-quarter-angle space. An axis without range is locked, so every degree about it counts. Pure arithmetic so it runs
/// outside Unity.
/// </summary>
internal static class JointLimitViolation
{
	private const float RadiansToDegrees = 180f / MathF.PI;
	private const float DegreesToRadians = MathF.PI / 180f;
	/// <summary>The native bridge locks an axis whose range is at or below 1e-4 rad.</summary>
	private const float LockedDegrees = 1e-4f * RadiansToDegrees;
	private const float LockedTanQuarter = 1e-6f;

	/// <param name="childFrame">Joint frame rotation in the child body (actor 0).</param>
	/// <param name="referenceRelative">Child rotation in the connected body's frame that the limits are centred on.</param>
	/// <param name="currentRelative">Child rotation in the connected body's frame now.</param>
	internal static void Measure(Quaternion childFrame, Quaternion referenceRelative, Quaternion currentRelative,
		float twistLowerDegrees, float twistUpperDegrees, float swingYDegrees, float swingZDegrees,
		out float twistViolationDegrees, out float swingViolationDegrees)
	{
		// PhysX: qB2qA = conj(cA2w) * cB2w, with cA2w = child * frame and cB2w = connected * reference * frame.
		Quaternion q = Quaternion.Normalize(Quaternion.Conjugate(childFrame) * Quaternion.Conjugate(currentRelative) * referenceRelative * childFrame);
		if (q.W < 0f) q = Quaternion.Negate(q);

		float twistLength = MathF.Sqrt(q.X * q.X + q.W * q.W);
		Quaternion twist = twistLength > 1e-6f ? new Quaternion(q.X / twistLength, 0f, 0f, q.W / twistLength) : Quaternion.Identity;
		float twistDegrees = 2f * MathF.Atan2(twist.X, twist.W) * RadiansToDegrees;
		float lower = MathF.Min(twistLowerDegrees, twistUpperDegrees);
		float upper = MathF.Max(twistLowerDegrees, twistUpperDegrees);
		twistViolationDegrees = MathF.Max(0f, MathF.Max(twistDegrees - upper, lower - twistDegrees));

		Quaternion swing = q * Quaternion.Conjugate(twist);
		if (swing.W < 0f) swing = Quaternion.Negate(swing);
		float tanY = swing.Y / (1f + swing.W);
		float tanZ = swing.Z / (1f + swing.W);
		float radius = MathF.Sqrt(tanY * tanY + tanZ * tanZ);
		if (radius < 1e-7f)
		{
			swingViolationDegrees = 0f;
			return;
		}
		float y = tanY / radius / TanQuarter(swingYDegrees);
		float z = tanZ / radius / TanQuarter(swingZDegrees);
		float limitRadius = 1f / MathF.Sqrt(y * y + z * z);
		swingViolationDegrees = MathF.Max(0f, 4f * (MathF.Atan(radius) - MathF.Atan(limitRadius)) * RadiansToDegrees);
	}

	private static float TanQuarter(float degrees) => degrees > LockedDegrees ? MathF.Tan(degrees * DegreesToRadians * 0.25f) : LockedTanQuarter;
}
