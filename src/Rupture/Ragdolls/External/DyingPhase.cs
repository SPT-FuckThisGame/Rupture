using System;

namespace Rupture.Ragdolls.External;

/// <summary>How strongly and for how long one joint holds its death pose, as a native residual drive.</summary>
public readonly struct DyingHold
{
	/// <summary>Spring stiffness toward the death pose (N·m/rad).</summary>
	public readonly float Stiffness;
	/// <summary>Damping (N·m·s/rad).</summary>
	public readonly float Damping;
	/// <summary>Torque cap per drive row (N·m).</summary>
	public readonly float Torque;
	/// <summary>Seconds until the hold has faded out; the native drive fades with a half-cosine over this time.</summary>
	public readonly float Seconds;

	public DyingHold(float stiffness, float damping, float torque, float seconds)
	{
		Stiffness = stiffness;
		Damping = damping;
		Torque = torque;
		Seconds = seconds;
	}
}

/// <summary>
/// The first moments of a death: each joint keeps holding the pose it died in and lets go on its own schedule, legs first,
/// then the trunk, then the neck and arms. The legs buckle while the hips keep the stance width and the arms lag, instead
/// of every joint going limp at once. Torques are sized for EFT's 75 kg human rig: a full-strength knee or hip about
/// carries a standing body. The schedule varies per death through <c>seed</c>.
/// </summary>
public static class DyingPhase
{
	/// <summary>Default strength multiplier.</summary>
	public const float DefaultStrength = 1f;
	/// <summary>Default seconds until the last joint lets go, before per-death variation.</summary>
	public const float DefaultSeconds = 0.6f;
	/// <summary>Longest hold the native bridge accepts (s).</summary>
	public const float MaxSeconds = 1f;
	/// <summary>Largest strength multiplier; keeps every drive inside the native bridge's validation range.</summary>
	public const float MaxStrength = 2f;
	/// <summary>Fraction of <see cref="DefaultSeconds"/> a lethal head or neck hit keeps: the brain stem stops at once.</summary>
	public const float HeadHitScale = 0.6f;

	/// <summary>Joint error (rad) at which a hold reaches its torque cap.</summary>
	private const float FullTorqueAngle = 0.25f;
	/// <summary>Damping as seconds of stiffness: the drive settles over roughly this time instead of ringing.</summary>
	private const float DampingSeconds = 0.08f;

	/// <summary>
	/// The hold for the joint whose child body is <paramref name="childBody"/>, or false for a body that has no hold.
	/// </summary>
	/// <param name="strength">Torque multiplier, 0 to <see cref="MaxStrength"/>.</param>
	/// <param name="seconds">Time until the last joint lets go before variation, 0 to <see cref="MaxSeconds"/>.</param>
	/// <param name="seed">Per-death variation; the same seed gives the same schedule on every peer.</param>
	public static bool TryGet(string childBody, float strength, float seconds, uint seed, out DyingHold hold)
	{
		hold = default;
		if (childBody == null || strength <= 0f || seconds <= 0f || !TryRegion(childBody, out float torque, out float release)) return false;
		// One draw stretches or shortens the whole death, a second jitters this joint's release within it.
		float death = 0.75f + 0.5f * Unit(seed);
		float jitter = 0.85f + 0.3f * Unit(Mix(seed, childBody));
		float duration = Math.Min(MaxSeconds, Math.Min(seconds, MaxSeconds) * death * release * jitter);
		torque *= Math.Min(strength, MaxStrength);
		float stiffness = torque / FullTorqueAngle;
		hold = new DyingHold(stiffness, stiffness * DampingSeconds, torque, duration);
		return duration > 0.01f;
	}

	/// <summary>A stable per-death seed (FNV-1a) from an identifier every peer agrees on, such as the profile ID.</summary>
	public static uint Seed(string identifier)
	{
		uint hash = 2166136261u;
		if (identifier == null) return hash;
		foreach (char character in identifier)
		{
			hash ^= character;
			hash *= 16777619u;
		}
		return hash;
	}

	/// <summary>Torque cap at strength 1 (N·m) and release time as a fraction of the death's duration, by region.</summary>
	private static bool TryRegion(string childBody, out float torque, out float release)
	{
		// Knees and hips carry the body and let go first; the trunk follows; neck and arms hold longest. A bent knee under a
		// standing 75 kg body needs 100-150 N·m (measured in scripts/Test-RagdollRig.ps1).
		if (Contains(childBody, "Calf")) { torque = 150f; release = 0.55f; return true; }
		if (Contains(childBody, "Thigh")) { torque = 150f; release = 0.7f; return true; }
		if (Contains(childBody, "Spine2")) { torque = 150f; release = 0.85f; return true; }
		if (Contains(childBody, "Spine3")) { torque = 100f; release = 0.85f; return true; }
		if (Contains(childBody, "Head") || Contains(childBody, "Neck")) { torque = 10f; release = 1f; return true; }
		if (Contains(childBody, "Upperarm")) { torque = 20f; release = 1f; return true; }
		if (Contains(childBody, "Forearm")) { torque = 8f; release = 1f; return true; }
		torque = release = 0f;
		return false;
	}

	private static bool Contains(string text, string part) => text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

	private static uint Mix(uint seed, string text)
	{
		uint hash = seed ^ 0x9E3779B9u;
		foreach (char character in text)
		{
			hash ^= character;
			hash *= 16777619u;
		}
		return hash;
	}

	/// <summary>Uniform value in [0, 1) from a hash, after an avalanche step so nearby seeds spread.</summary>
	private static float Unit(uint hash)
	{
		hash ^= hash >> 16;
		hash *= 0x7FEB352Du;
		hash ^= hash >> 15;
		hash *= 0x846CA68Bu;
		hash ^= hash >> 16;
		return (hash >> 8) * (1f / 16777216f);
	}
}
