using System.Reflection;
using System;
using EFT;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;
using Rupture.Impacts;

namespace Rupture.Ragdolls.Patches;

internal sealed class GrenadeDeadBodiesPatch : RupturePatch
{
	private static readonly HookProbe Probe = new HookProbe(nameof(GrenadeDeadBodiesPatch));

	protected override MethodBase GetTargetMethod() =>
		Target(typeof(Grenade), "Explosion", typeof(Grenade), typeof(IExplosiveItem), typeof(Vector3), typeof(int),
			typeof(EFT.Ballistics.IBallisticsCalculator), typeof(EFT.InventoryLogic.Item), typeof(Vector3), typeof(bool));

	[PatchPrefix]
	private static void Prefix(IExplosiveItem grenadeItem, Vector3 grenadePosition, Vector3 shift, out ExplosionEventScope __state)
	{
		Probe.Hit();
		__state = default;
		try
		{
			__state = ExplosionEventScope.Enter(grenadePosition + shift);
			// Every peer runs this for thrown grenades; the blast hook dedupes the host's second report.
			if (grenadeItem != null && grenadeItem.GetStrength > 0f)
				Rupture.Dismemberment.Classes.BloodStreams.BloodTracks.Blast(grenadePosition + shift, grenadeItem.MaxExplosionDistance);
		}
		catch (Exception exception) { Probe.Fail(exception); }
	}

	[PatchFinalizer]
	private static Exception Finalizer(Exception __exception, ExplosionEventScope __state)
	{
		try { ExplosionEventScope.Restore(__state); }
		catch (Exception exception) { Probe.Fail(exception); }
		return __exception;
	}

	[PatchPostfix]
	private static void Postfix(IExplosiveItem grenadeItem, Vector3 grenadePosition, Vector3 shift)
	{
		try
		{
			// EFT applies this offset before creating radial damage and fragments.
			GrenadePhysics.ApplyAuthorityRadialImpulse(grenadeItem, grenadePosition + shift);
		}
		catch (Exception exception) { Probe.Fail(exception); }
	}
}
