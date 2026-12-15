using System;
using System.Numerics;
using Rupture.Ragdolls.Classes;

// JointLimitViolation.cs is compiled into this assembly. Limits mirror EFT's head joint: twist -40/25, swing 25/0 (locked).
internal static class JointLimitViolationTests
{
	private const float Tolerance = 0.05f;

	private static void Check(bool value, string message)
	{
		if (!value) throw new InvalidOperationException("FAIL: " + message);
		Console.WriteLine("PASS: " + message);
	}

	internal static void Run()
	{
		Quaternion identity = Quaternion.Identity;
		Measure(identity, identity, identity, out float twist, out float swing);
		Check(twist == 0f && swing == 0f, "a joint at its reference pose violates nothing");

		Quaternion reference = AxisAngle(Vector3.UnitX, 30f) * AxisAngle(Vector3.UnitY, -10f);
		Measure(identity, reference, reference, out twist, out swing);
		Check(twist < Tolerance && swing < Tolerance, "the limits are centred on a non-identity reference");

		// qB2qA is the inverse of the child's rotation from the reference, so child twist -60 deg reads as +60 deg.
		Measure(identity, identity, AxisAngle(Vector3.UnitX, -60f), out twist, out swing);
		Check(Near(twist, 35f) && swing < Tolerance, "twist past the upper limit reports the excess in degrees");
		Measure(identity, identity, AxisAngle(Vector3.UnitX, 50f), out twist, out _);
		Check(Near(twist, 10f), "twist past the lower limit reports the excess in degrees");
		Measure(identity, identity, AxisAngle(Vector3.UnitX, -20f), out twist, out _);
		Check(twist == 0f, "twist inside the asymmetric range violates nothing");

		Measure(identity, identity, AxisAngle(Vector3.UnitY, -40f), out twist, out swing);
		Check(twist < Tolerance && Near(swing, 15f), "swing past the cone reports the excess along its direction");
		Measure(identity, identity, AxisAngle(Vector3.UnitZ, 10f), out _, out swing);
		Check(Near(swing, 10f), "swing about a locked axis counts every degree");

		// The frame maps joint X to child Y, so twist is rotation about the child's Y axis.
		Quaternion frame = AxisAngle(Vector3.UnitZ, 90f);
		Measure(frame, identity, AxisAngle(Vector3.UnitY, -60f), out twist, out swing);
		Check(Near(twist, 35f) && swing < Tolerance, "the joint frame selects the twist axis");
	}

	private static void Measure(Quaternion frame, Quaternion reference, Quaternion current, out float twist, out float swing)
	{
		JointLimitViolation.Measure(frame, reference, current, -40f, 25f, 25f, 0f, out twist, out swing);
	}

	private static Quaternion AxisAngle(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180f);

	private static bool Near(float value, float expected) => MathF.Abs(value - expected) < Tolerance;
}
