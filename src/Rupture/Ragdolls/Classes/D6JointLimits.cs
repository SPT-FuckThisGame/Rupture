using System;
using System.Numerics;

namespace Rupture.Ragdolls.Classes;

/// <summary>
/// A D6 joint's angular limits evaluated the way PhysX 4.1 evaluates them (ExtD6Joint.cpp): the connected frame in the
/// child frame (<c>cA2w.transformInv(cB2w)</c>), split into a twist about the frame's X axis and a swing checked against the
/// elliptical cone in tan-quarter-angle space. An axis without range is locked, so every degree about it is outside the
/// limits. Pure arithmetic so it runs outside Unity.
/// </summary>
internal static class D6JointLimits
{
	private const float RadiansToDegrees = 180f / MathF.PI;
	private const float DegreesToRadians = MathF.PI / 180f;
	/// <summary>The native bridge locks an axis whose range is at or below 1e-4 rad.</summary>
	private const float LockedDegrees = 1e-4f * RadiansToDegrees;
	private const float LockedTanQuarter = 1e-6f;

	/// <summary>How far the joint sits outside its twist range and its swing cone, in degrees.</summary>
	/// <param name="childFrame">Joint frame rotation in the child body (actor 0).</param>
	/// <param name="referenceRelative">Child rotation in the connected body's frame that the limits are centred on.</param>
	/// <param name="currentRelative">Child rotation in the connected body's frame now.</param>
	internal static void Measure(Quaternion childFrame, Quaternion referenceRelative, Quaternion currentRelative,
		float twistLowerDegrees, float twistUpperDegrees, float swingYDegrees, float swingZDegrees,
		out float twistViolationDegrees, out float swingViolationDegrees)
	{
		Split(JointSpace(childFrame, referenceRelative, currentRelative), out float twistDegrees, out _, out float tanY, out float tanZ);
		twistViolationDegrees = MathF.Max(0f, MathF.Max(twistDegrees - MathF.Max(twistLowerDegrees, twistUpperDegrees),
			MathF.Min(twistLowerDegrees, twistUpperDegrees) - twistDegrees));
		float radius = MathF.Sqrt(tanY * tanY + tanZ * tanZ);
		swingViolationDegrees = radius < 1e-7f ? 0f
			: MathF.Max(0f, 4f * (MathF.Atan(radius) - MathF.Atan(LimitRadius(tanY, tanZ, radius, swingYDegrees, swingZDegrees))) * RadiansToDegrees);
	}

	/// <summary>
	/// The child rotation in the connected body's frame nearest to <paramref name="currentRelative"/> that the limits allow:
	/// twist clamped into its range and swing pulled back onto the cone along its own direction. A rotation already inside
	/// the limits is returned unchanged.
	/// </summary>
	internal static Quaternion Clamp(Quaternion childFrame, Quaternion referenceRelative, Quaternion currentRelative,
		float twistLowerDegrees, float twistUpperDegrees, float swingYDegrees, float swingZDegrees)
	{
		Quaternion q = JointSpace(childFrame, referenceRelative, currentRelative);
		Split(q, out float twistDegrees, out Quaternion twist, out float tanY, out float tanZ);
		float clampedTwist = MathF.Min(MathF.Max(twistDegrees, MathF.Min(twistLowerDegrees, twistUpperDegrees)), MathF.Max(twistLowerDegrees, twistUpperDegrees));
		float radius = MathF.Sqrt(tanY * tanY + tanZ * tanZ);
		float limitRadius = radius < 1e-7f ? radius : LimitRadius(tanY, tanZ, radius, swingYDegrees, swingZDegrees);
		if (clampedTwist == twistDegrees && radius <= limitRadius) return currentRelative;

		if (clampedTwist != twistDegrees)
		{
			float half = clampedTwist * DegreesToRadians * 0.5f;
			twist = new Quaternion(MathF.Sin(half), 0f, 0f, MathF.Cos(half));
		}
		if (radius > limitRadius)
		{
			tanY *= limitRadius / radius;
			tanZ *= limitRadius / radius;
		}
		// A tan-quarter vector t is the swing (0, 2t, 1 - |t|^2) / (1 + |t|^2).
		float squared = tanY * tanY + tanZ * tanZ;
		var swing = new Quaternion(0f, 2f * tanY / (1f + squared), 2f * tanZ / (1f + squared), (1f - squared) / (1f + squared));
		Quaternion clamped = swing * twist;
		return Quaternion.Normalize(referenceRelative * childFrame * Quaternion.Conjugate(clamped) * Quaternion.Conjugate(childFrame));
	}

	/// <summary>PhysX's qB2qA with cA2w = child * frame and cB2w = connected * reference * frame, on the w &gt;= 0 hemisphere.</summary>
	private static Quaternion JointSpace(Quaternion childFrame, Quaternion referenceRelative, Quaternion currentRelative)
	{
		Quaternion q = Quaternion.Normalize(Quaternion.Conjugate(childFrame) * Quaternion.Conjugate(currentRelative) * referenceRelative * childFrame);
		return q.W < 0f ? Quaternion.Negate(q) : q;
	}

	/// <summary>Ps::separateSwingTwist: twist about X, then the swing's tan-quarter-angle components about Y and Z.</summary>
	private static void Split(Quaternion q, out float twistDegrees, out Quaternion twist, out float tanY, out float tanZ)
	{
		float twistLength = MathF.Sqrt(q.X * q.X + q.W * q.W);
		twist = twistLength > 1e-6f ? new Quaternion(q.X / twistLength, 0f, 0f, q.W / twistLength) : Quaternion.Identity;
		twistDegrees = 2f * MathF.Atan2(twist.X, twist.W) * RadiansToDegrees;
		Quaternion swing = q * Quaternion.Conjugate(twist);
		if (swing.W < 0f) swing = Quaternion.Negate(swing);
		tanY = swing.Y / (1f + swing.W);
		tanZ = swing.Z / (1f + swing.W);
	}

	/// <summary>Tan-quarter radius of the cone's edge in the swing's direction.</summary>
	private static float LimitRadius(float tanY, float tanZ, float radius, float swingYDegrees, float swingZDegrees)
	{
		float y = tanY / radius / TanQuarter(swingYDegrees);
		float z = tanZ / radius / TanQuarter(swingZDegrees);
		return 1f / MathF.Sqrt(y * y + z * z);
	}

	private static float TanQuarter(float degrees) => degrees > LockedDegrees ? MathF.Tan(degrees * DegreesToRadians * 0.25f) : LockedTanQuarter;
}
