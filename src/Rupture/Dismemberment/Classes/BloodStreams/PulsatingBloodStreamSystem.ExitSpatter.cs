using System;
using EFT.Interactive;
using Rupture.Dismemberment.Classes.Packets;
using Rupture.Ragdolls.Classes;
using UnityEngine;

namespace Rupture.Dismemberment.Classes.BloodStreams;

/// <summary>
/// Exit wound spatter: when a bullet really leaves a body (EFT already spawned the continuing
/// deviation/fragmentation child shots), blood is thrown along the exit directions and lands through
/// the stream system's queued impact pipeline. Purely local and cosmetic: no packets, every machine
/// that simulates the shot paints its own decals.
/// </summary>
internal static partial class PulsatingBloodStreamSystem
{
	private const int ExitDecalsPerFrame = 4;
	private const int ExitDecalsPerSecond = 32;
	// Procedural stains are one GPU record each; exit sprays and entry back spatter share this larger budget.
	private const int ProceduralExitStainsPerFrame = 12;
	private const int ProceduralExitStainsPerSecond = 96;
	private const float ExitDecalCooldown = 0.5f;
	private const float ExitDecalCellSize = 0.09f;
	private const int ExitQueueCapacity = 48;
	private const int MaximumExitDirections = 3;
	private const int MinimumExitDroplets = 3;
	private const int MaximumExitDroplets = 8;
	private const int MaximumFragmentDropletBonus = 2;
	private const int ExitTrajectorySegments = 4;
	private const int ExitCoreSegments = 5;
	// Exit blood flies until its arc ends; with drag even the fastest spray lands within about 6 m.
	private const float ExitFlightSeconds = 1.4f;
	// Linear air drag (1/s): the bulk of the spray carries furthest, fine droplets slow sooner.
	private const float ExitCoreDrag = 2.8f;
	private const float ExitDropletMinimumDrag = 3f;
	private const float ExitDropletMaximumDrag = 5f;
	private const float ExitHeavyCoreSpeedBonus = 0.25f;
	private const float ExitDropletMinimumSpeed = 4f;
	private const float ExitDropletMaximumSpeed = 16f;
	private const float ExitConeMinimumDegrees = 6f;
	private const float ExitConeMaximumDegrees = 14f;
	private const float ExitFragmentConeBonusDegrees = 6f;
	private const float ExitMinimumStrength = 0.08f;
	private const float ExitFragmentationStrengthFloor = 0.35f;
	private const float ExitReferenceJoules = 1200f;
	private const float ExitReferenceDamage = 70f;
	// Above the references, full-power rifle, .338 and 12.7 mm exits keep growing ("heavy", 0..1):
	// energy on a log scale up to 12x the reference (about 12.7x108), damage linearly up to 180.
	private const float ExitHeavyEnergyRatio = 12f;
	private const float ExitHeavyDamage = 180f;
	private const int MaximumHeavyExitDroplets = 4;
	private const float ExitHeavyConeBonusDegrees = 5f;
	private const float ExitHeavyExtentBonus = 0.7f;
	private const float ExitProbeDistance = 0.8f;
	private const float ExitSurfaceOffset = 0.005f;
	private const float ExitFallbackOffset = 0.05f;
	private const uint ExitSeedSalt = 0xE817D5A7u;
	// Impacts are tagged by DripImpact.Exit, not by kind: BloodStreamTriggerKind is network-persisted and
	// UpdateDecals ignores the kind of exit impacts. HeavyWound is only a neutral placeholder.
	private const BloodStreamTriggerKind ExitImpactKind = BloodStreamTriggerKind.HeavyWound;

	private static readonly DecalCell[] ExitDecalCells = new DecalCell[64];
	private static readonly Vector3[] ExitDirections = new Vector3[MaximumExitDirections];
	private static readonly Vector3[] ExitWallHits = new Vector3[MaximumExitDirections];
	private static readonly float[] ExitWallExtents = new float[MaximumExitDirections];
	private static int _exitDecalCellWriteIndex;
	private static int _exitDecalsThisFrame;
	private static int _exitDecalsThisSecond;
	private static bool _exitSpatterFaulted;

	/// <summary>
	/// Whether Rupture paints exit spatter instead of EFT's single back-spatter decal. The same predicate
	/// gates emission and the vanilla suppression prefix, so a disabled or failed feature leaves vanilla intact.
	/// </summary>
	internal static bool ExitSpatterActive() =>
		!_exitSpatterFaulted && RuptureConfiguration.EnableBloodEffects?.Value == true &&
		RuptureConfiguration.ExitWoundSpatter?.Value == true && !MultiplayerRuntime.Current.IsHeadless;

	/// <summary>
	/// Emits exit spatter for a body hit whose projectile continues past the body. Called from the
	/// ShotDelegate prefix, where EFT has already created the continuing child shots.
	/// </summary>
	/// <remarks>This is the patch boundary: failures disable the feature once and restore vanilla.</remarks>
	internal static void EmitExitSpatter(EFT.Ballistics.Shot shot)
	{
		if (shot == null || !ExitSpatterActive()) return;
		try
		{
			EmitExitSpatterCore(shot);
		}
		catch (Exception exception)
		{
			_exitSpatterFaulted = true;
			RupturePlugin.Log.LogError("Exit wound spatter failed and was disabled for this session; EFT's back-spatter decal is restored: " + exception);
		}
	}

	private static void EmitExitSpatterCore(EFT.Ballistics.Shot shot)
	{
		if (shot.IsFlyingOutOfTime) return;
		EFT.Ballistics.Shot.EBulletState state = shot.BulletState;
		bool fragmentation = state == EFT.Ballistics.Shot.EBulletState.FragmentationHit;
		if (!fragmentation && state != EFT.Ballistics.Shot.EBulletState.DeviationHit) return;
		var children = shot.Fragments;
		if (children == null || children.Count == 0) return;
		if (!shot.IsForwardHit || shot.BlockedBy.HasValue || shot.DeflectedBy.HasValue || shot.AvoidAdditionalDamage ||
			!(shot.Damage > 0f)) return;
		Vector3 hitPoint = shot.HitPoint;
		if (!IsFinite(hitPoint) || !TryResolveBodyHit(shot, out _, out _, out _)) return;

		int directions = 0;
		Vector3 mean = Vector3.zero;
		float joules = 0f, damage = 0f;
		for (int index = 0; index < children.Count; index++)
		{
			EFT.Ballistics.Shot child = children[index];
			Vector3 direction = child.Direction;
			float speed = child.CurrentVelocity.magnitude;
			if (!IsFinite(direction) || !IsFinite(speed) || direction.sqrMagnitude < 0.0001f) continue;
			direction.Normalize();
			mean += direction;
			// Kinetic energy of the child in joules (BulletMassGram is grams).
			joules += 0.0005f * child.BulletMassGram * speed * speed;
			damage += child.Damage;
			if (directions >= MaximumExitDirections) continue;
			ExitDirections[directions++] = direction;
		}
		if (directions == 0 || mean.sqrMagnitude < 0.0001f) return;
		mean.Normalize();

		float strength = 0.65f * Mathf.Clamp01(joules / ExitReferenceJoules) + 0.35f * Mathf.Clamp01(damage / ExitReferenceDamage);
		if (fragmentation) strength = Mathf.Max(strength, ExitFragmentationStrengthFloor);
		// Written as a negated comparison so NaN strength is rejected too.
		if (!(strength >= ExitMinimumStrength)) return;
		strength = Mathf.Min(strength, 1f);
		float heavy = Mathf.Max(
			joules > ExitReferenceJoules ? Mathf.Clamp01(Mathf.Log(joules / ExitReferenceJoules) / Mathf.Log(ExitHeavyEnergyRatio)) : 0f,
			Mathf.Clamp01((damage - ExitReferenceDamage) / (ExitHeavyDamage - ExitReferenceDamage)));
		// Exit impacts carry strength + heavy (0..2); the spatter size reads both parts.
		float power = strength + heavy;

		float now = Time.realtimeSinceStartup;
		Vector3 origin = ResolveExitOrigin(shot.HitCollider, hitPoint, mean);
		uint seed = Hash(shot.Player?.iPlayer?.ProfileId, (uint)shot.FireIndex, (uint)shot.FragmentIndex,
			ExitSeedSalt ^ (uint)shot.RandomSeed ^ HashPoint(hitPoint));
		int queued = CountQueuedExitImpacts();
		bool procedural = EnvironmentBlood.TryGetWriter(out _);
		int wallHits = 0;
		float baseSpeed = Mathf.Lerp(ExitDropletMinimumSpeed, ExitDropletMaximumSpeed, strength);
		Vector3 gravity = Physics.gravity;

		// One splash per exit direction: the bulk of the blood flies along it, slows in the air and lands where
		// its arc ends, on a close wall almost straight on, on the floor behind the target in the open.
		// With procedural blood it becomes one spatter stain sized by strength and distance.
		float coreSpeed = baseSpeed * (1f + ExitHeavyCoreSpeedBonus * heavy);
		for (int index = 0; index < directions && queued < ExitQueueCapacity; index++)
		{
			Vector3 launch = ExitDirections[index] * coreSpeed;
			PredictImpact(origin, launch, gravity, ExitFlightSeconds, ExitCoreSegments,
				out bool hasImpact, out float age, out Vector3 point, out Vector3 normal, ExitCoreDrag);
			if (!hasImpact) continue;
			float travel = (point - origin).magnitude;
			if (!QueueImpact(now + Mathf.Max(0.02f, age), point, normal, VelocityAt(launch, gravity, age, ExitCoreDrag), ExitImpactKind,
				power, seed ^ (uint)(index + 1) * 0x9E3779B9u, 1, true, exit: true, travel: travel)) continue;
			queued++;
			ExitWallHits[wallHits] = point;
			ExitWallExtents[wallHits++] = ExitSpatterExtent(power, travel);
		}

		// Ballistic droplets in a cone around the exit direction; finer drops slow down sooner and fall short.
		int droplets = Mathf.RoundToInt(Mathf.Lerp(MinimumExitDroplets, MaximumExitDroplets, strength));
		droplets += Mathf.RoundToInt(MaximumHeavyExitDroplets * heavy);
		if (fragmentation) droplets += Mathf.Min(children.Count - 1, MaximumFragmentDropletBonus);
		float coneDegrees = Mathf.Lerp(ExitConeMinimumDegrees, ExitConeMaximumDegrees, strength) +
			ExitHeavyConeBonusDegrees * heavy + (fragmentation ? ExitFragmentConeBonusDegrees : 0f);
		float spread = Mathf.Tan(coneDegrees * Mathf.Deg2Rad);
		Vector3 tangent = Vector3.Cross(mean, Mathf.Abs(mean.y) < 0.85f ? Vector3.up : Vector3.right).normalized;
		Vector3 bitangent = Vector3.Cross(mean, tangent);
		for (int droplet = 0; droplet < droplets && queued < ExitQueueCapacity; droplet++)
		{
			Vector2 offset = RandomInsideUnitCircle(ref seed) * spread;
			Vector3 direction = (mean + tangent * offset.x + bitangent * offset.y).normalized;
			float speed = baseSpeed * Mathf.Lerp(0.6f, 1f, Next01(ref seed));
			float drag = Mathf.Lerp(ExitDropletMinimumDrag, ExitDropletMaximumDrag, Next01(ref seed));
			Vector3 launch = direction * speed;
			PredictImpact(origin, launch, gravity, ExitFlightSeconds, ExitTrajectorySegments,
				out bool hasImpact, out float age, out Vector3 point, out Vector3 normal, drag);
			if (!hasImpact) continue;
			// The spatter stain already draws its own droplets; only drops beyond it add stains.
			if (procedural && InsideExitSpatter(point, wallHits)) continue;
			if (QueueImpact(now + Mathf.Max(0.02f, age), point, normal, VelocityAt(launch, gravity, age, drag), ExitImpactKind, power, seed,
				0, false, exit: true)) queued++;
		}
	}

	/// <summary>
	/// Spray size on the wall from exit power (strength 0..1 plus heavy 0..1): stronger exits throw more
	/// blood, heavy calibers up to 1.7 times more, and the cone widens with distance.
	/// </summary>
	private static float ExitSpatterExtent(float power, float distance) =>
		Mathf.Lerp(0.18f, 0.5f, power) * (1f + ExitHeavyExtentBonus * Mathf.Clamp01(power - 1f)) *
		Mathf.Lerp(0.75f, 1.35f, Mathf.Clamp01(distance / 3f));

	/// <summary>Blood reaching the wall: less from weak exits and from far walls.</summary>
	private static float ExitSpatterVolume(float strength, float distance) =>
		Mathf.Lerp(0.5f, 1f, strength) * Mathf.Lerp(1f, 0.55f, Mathf.Clamp01(distance / 5f));

	private static bool InsideExitSpatter(Vector3 point, int wallHits)
	{
		for (int index = 0; index < wallHits; index++)
		{
			float extent = ExitWallExtents[index];
			if ((point - ExitWallHits[index]).sqrMagnitude < extent * extent) return true;
		}
		return false;
	}

	/// <summary>
	/// Living body part (armor plates excluded: their deviation child exists even when the body behind stops
	/// the bullet, and the through shot would paint twice), or a corpse hit resolved exactly like
	/// ImpactStateService.CorpseImpact, so corpse gear colliders and the independent weapon body never spatter.
	/// Exactly one of <paramref name="bodyPart"/> and <paramref name="corpse"/> is set on success.
	/// </summary>
	internal static bool TryResolveBodyHit(EFT.Ballistics.Shot shot, out BodyPartCollider bodyPart, out Corpse corpse, out EBodyPart part)
	{
		bodyPart = null;
		corpse = null;
		part = EBodyPart.Common;
		if (shot.HittedBallisticCollider is ArmorPlateCollider) return false;
		if (shot.HittedBallisticCollider is BodyPartCollider direct)
		{
			bodyPart = direct;
			part = direct.BodyPartType;
			return true;
		}
		Collider collider = shot.HitCollider;
		if (collider == null) return false;
		corpse = collider.GetComponentInParent<Corpse>();
		if (corpse == null) ShadowRagdollWorld.TryResolveHitCorpse(collider, out corpse);
		return corpse != null && !ShadowRagdollWorld.IsIndependentWeaponHit(corpse, collider) &&
			RagdollCoordinator.TryGetInteractionTarget(corpse, out CorpseInteractionTarget target) &&
			RagdollCoordinator.TryResolveCorpseBodyPart(target, collider, out part, out _) &&
			Rupture.Impacts.ImpactStateService.CorpsePart(part);
	}

	private static Vector3 ResolveExitOrigin(Collider collider, Vector3 hitPoint, Vector3 direction)
	{
		if (collider != null)
		{
			// Probe from beyond the body back toward the entry: the surface found is where the projectile leaves it.
			var probe = new Ray(hitPoint + direction * ExitProbeDistance, -direction);
			if (collider.Raycast(probe, out RaycastHit surface, ExitProbeDistance)) return surface.point + direction * ExitSurfaceOffset;
		}
		return hitPoint + direction * ExitFallbackOffset;
	}

	private static uint HashPoint(Vector3 point)
	{
		unchecked
		{
			return (uint)(int)(point.x * 997f) * 73856093u ^ (uint)(int)(point.y * 997f) * 19349663u ^
				(uint)(int)(point.z * 997f) * 83492791u;
		}
	}

	/// <summary>Queued exit and back-spatter impacts; both share <see cref="ExitQueueCapacity"/>.</summary>
	private static int CountQueuedExitImpacts()
	{
		int count = 0;
		for (int index = 0; index < DripImpacts.Length; index++)
			if (DripImpacts[index].Active && (DripImpacts[index].Exit || DripImpacts[index].Back)) count++;
		return count;
	}

	private static bool ReserveExitDecalCell(Vector3 point, float now) =>
		ReserveDecalCell(ExitDecalCells, ref _exitDecalCellWriteIndex, point, now, ExitDecalCooldown, ExitDecalCellSize);

	private static void ResetExitSpatter()
	{
		Array.Clear(ExitDecalCells, 0, ExitDecalCells.Length);
		_exitDecalCellWriteIndex = 0;
		_exitDecalsThisFrame = 0;
		_exitDecalsThisSecond = 0;
	}
}
