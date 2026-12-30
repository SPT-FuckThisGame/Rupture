using System;
using System.Collections.Generic;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;

namespace Rupture.Dismemberment.Classes.BloodStreams;

/// <summary>
/// Entry back spatter: a hit that reaches flesh throws a short burst of fine droplets back toward the shooter.
/// They fall within about a metre, mostly on the floor in front of the target. Far less blood than an exit
/// spray, a third and no mist through penetrated armor (rounds the armor stopped never get here), half on
/// corpses. Only procedural environment blood draws it (one EFT decal per droplet would be far too big).
/// Purely local and cosmetic, like exit spatter.
/// </summary>
internal static partial class PulsatingBloodStreamSystem
{
	private const int MinimumBackDroplets = 6;
	private const int MaximumBackDroplets = 12;
	private const int BackDropletCap = 20;
	private const float BackHeadDropletFactor = 1.6f;
	private const float BackCorpseDropletFactor = 0.5f;
	// Penetrated armor and the clothing under it catch most of the blowback.
	private const float BackArmorDropletFactor = 0.35f;
	// A round that stops in the body dumps all its energy there and blows more blood back out of the entry.
	private const float BackStoppedFactor = 1.5f;
	private const float BackMistMinimumSpeed = 1.2f;
	private const float BackMistMaximumSpeed = 2.2f;
	// Energy (J) at which back spatter reaches its full droplet count and speed; 7.62x51 is about 3300 J.
	private const float BackReferenceJoules = 3000f;
	private const float BackConeDegrees = 40f;
	private const float BackDropletMinimumSpeed = 0.8f;
	private const float BackDropletMaximumSpeed = 2.6f;
	// Fine mist: strong air drag keeps it within about 0.8 m; long enough to fall from head height (about 0.8 s with drag).
	private const float BackDropletDrag = 3.5f;
	private const float BackDropletFlightSeconds = 1.2f;
	private const int BackTrajectorySegments = 3;
	private const float BackSurfaceOffset = 0.01f;
	// One burst per target per interval, so a full-auto dump speckles the floor instead of carpeting it.
	private const float BackTargetCooldown = 0.15f;
	private const uint BackSeedSalt = 0x5BD1E995u;

	private static readonly int[] BackTargetIds = new int[8];
	private static readonly float[] BackTargetTimes = new float[8];
	private static readonly Il2CppSystem.Collections.Generic.List<ArmorComponent> BackArmor =
		new Il2CppSystem.Collections.Generic.List<ArmorComponent>(8);
	private static int _backTargetWriteIndex;
	private static bool _backSpatterFaulted;

	internal static bool BackSpatterActive() =>
		!_backSpatterFaulted && RuptureConfiguration.EnableBloodEffects?.Value == true &&
		RuptureConfiguration.EntryBackSpatter?.Value == true && !MultiplayerRuntime.Current.IsHeadless &&
		EnvironmentBlood.TryGetWriter(out _);

	/// <summary>Emits entry back spatter for a body hit. Called from the ShotDelegate prefix.</summary>
	/// <remarks>This is the patch boundary: failures disable the feature for the session.</remarks>
	internal static void EmitBackSpatter(EFT.Ballistics.Shot shot)
	{
		if (shot == null || !BackSpatterActive()) return;
		try
		{
			EmitBackSpatterCore(shot);
		}
		catch (Exception exception)
		{
			_backSpatterFaulted = true;
			RupturePlugin.Log.LogError("Entry back spatter failed and was disabled for this session: " + exception);
		}
	}

	private static void EmitBackSpatterCore(EFT.Ballistics.Shot shot)
	{
		if (shot.IsFlyingOutOfTime || !shot.IsForwardHit || shot.BlockedBy.HasValue || shot.DeflectedBy.HasValue ||
			shot.AvoidAdditionalDamage || !(shot.Damage > 0f)) return;
		Vector3 hitPoint = shot.HitPoint;
		if (!IsFinite(hitPoint) || !TryResolveBodyHit(shot, out BodyPartCollider bodyPart, out Corpse corpse, out EBodyPart part)) return;

		float amount = 1f;
		bool armored = false;
		int targetId;
		if (bodyPart != null)
		{
			if (!(bodyPart.Player is EFT.Player player)) return;
			targetId = player.GetInstanceID();
			if (player.HealthController == null || !player.HealthController.IsAlive) amount = BackCorpseDropletFactor;
			// The armor roll already ran (BlockedBy is set before the ShotDelegate): a covered zone here was penetrated.
			else if (ArmorCovers(player, bodyPart.BodyPartColliderType))
			{
				amount = BackArmorDropletFactor;
				armored = true;
			}
		}
		else
		{
			targetId = corpse.GetInstanceID();
			amount = BackCorpseDropletFactor;
		}

		// No continuing child shot: the round stopped inside (see the exit spatter gate).
		if (shot.Fragments == null || shot.Fragments.Count == 0) amount *= BackStoppedFactor;
		Vector3 velocity = shot.CurrentVelocity;
		float speed = velocity.magnitude;
		Vector3 back = speed > 0.01f ? -velocity / speed : -shot.Direction;
		if (!IsFinite(back) || back.sqrMagnitude < 0.0001f) return;
		back.Normalize();
		float now = Time.realtimeSinceStartup;
		if (!ReserveBackTarget(targetId, now)) return;

		// Kinetic energy in joules (BulletMassGram is grams).
		float energy = Mathf.Clamp01(0.0005f * shot.BulletMassGram * speed * speed / BackReferenceJoules);
		if (!IsFinite(energy)) energy = 0f;
		float count = Mathf.Lerp(MinimumBackDroplets, MaximumBackDroplets, energy) * amount;
		if (part == EBodyPart.Head) count *= BackHeadDropletFactor;
		int droplets = Mathf.Clamp(Mathf.RoundToInt(count), 1, BackDropletCap);

		Vector3 origin = hitPoint + back * BackSurfaceOffset;
		Vector3 tangent = Vector3.Cross(back, Mathf.Abs(back.y) < 0.85f ? Vector3.up : Vector3.right).normalized;
		Vector3 bitangent = Vector3.Cross(back, tangent);
		Vector3 gravity = Physics.gravity;
		float spread = Mathf.Tan(BackConeDegrees * Mathf.Deg2Rad);
		float speedScale = Mathf.Lerp(0.85f, 1.15f, energy);
		uint seed = Hash(shot.Player?.iPlayer?.ProfileId, (uint)shot.FireIndex, (uint)shot.FragmentIndex,
			BackSeedSalt ^ (uint)shot.RandomSeed ^ HashPoint(hitPoint));
		int queued = CountQueuedExitImpacts();
		// The visible mark: a small fine spray where the bulk of the blowback comes down. Armor holds the mist back.
		if (!armored && queued < ExitQueueCapacity)
		{
			Vector3 launch = back * (Mathf.Lerp(BackMistMinimumSpeed, BackMistMaximumSpeed, energy) * speedScale);
			PredictImpact(origin, launch, gravity, BackDropletFlightSeconds, BackTrajectorySegments,
				out bool hasMist, out float mistAge, out Vector3 mistPoint, out Vector3 mistNormal, BackDropletDrag);
			float mistStrength = Mathf.Clamp01(Mathf.Lerp(0.3f, 0.8f, energy) * amount * (part == EBodyPart.Head ? 1.25f : 1f));
			if (hasMist && QueueImpact(now + Mathf.Max(0.02f, mistAge), mistPoint, mistNormal, VelocityAt(launch, gravity, mistAge, BackDropletDrag),
				ExitImpactKind, mistStrength, seed ^ 0xB5297A4Du, 1, true, back: true)) queued++;
		}
		for (int droplet = 0; droplet < droplets && queued < ExitQueueCapacity; droplet++)
		{
			Vector2 offset = RandomInsideUnitCircle(ref seed) * spread;
			Vector3 direction = (back + tangent * offset.x + bitangent * offset.y).normalized;
			float dropletSpeed = Mathf.Lerp(BackDropletMinimumSpeed, BackDropletMaximumSpeed, Next01(ref seed)) * speedScale;
			float strength = Mathf.Lerp(0.3f, 0.8f, energy) * Mathf.Lerp(0.6f, 1f, Next01(ref seed));
			Vector3 launch = direction * dropletSpeed;
			PredictImpact(origin, launch, gravity, BackDropletFlightSeconds, BackTrajectorySegments,
				out bool hasImpact, out float age, out Vector3 point, out Vector3 normal, BackDropletDrag);
			if (!hasImpact) continue;
			if (QueueImpact(now + Mathf.Max(0.02f, age), point, normal, VelocityAt(launch, gravity, age, BackDropletDrag), ExitImpactKind,
				strength, seed, 0, false, back: true)) queued++;
		}
	}

	/// <summary>Worn, intact armor covering the hit zone; with no <c>BlockedBy</c> on the shot, the round went through it.</summary>
	private static bool ArmorCovers(EFT.Player player, EBodyPartColliderType colliderType)
	{
		Inventory inventory = player.Inventory;
		if (inventory == null) return false;
		BackArmor.Clear();
		inventory.GetPutOnArmorsNonAlloc(BackArmor);
		bool covered = false;
		for (int index = 0; index < BackArmor.Count && !covered; index++)
		{
			ArmorComponent armor = BackArmor[index];
			covered = armor.Repairable.Durability > 0f && armor.ShotMatches(colliderType, 0);
		}
		BackArmor.Clear();
		return covered;
	}

	private static bool ReserveBackTarget(int targetId, float now)
	{
		for (int index = 0; index < BackTargetIds.Length; index++)
		{
			if (BackTargetIds[index] != targetId) continue;
			if (now - BackTargetTimes[index] < BackTargetCooldown) return false;
			BackTargetTimes[index] = now;
			return true;
		}
		BackTargetIds[_backTargetWriteIndex] = targetId;
		BackTargetTimes[_backTargetWriteIndex] = now;
		_backTargetWriteIndex = (_backTargetWriteIndex + 1) % BackTargetIds.Length;
		return true;
	}

	private static void ResetBackSpatter()
	{
		Array.Clear(BackTargetIds, 0, BackTargetIds.Length);
		Array.Clear(BackTargetTimes, 0, BackTargetTimes.Length);
		_backTargetWriteIndex = 0;
	}
}
