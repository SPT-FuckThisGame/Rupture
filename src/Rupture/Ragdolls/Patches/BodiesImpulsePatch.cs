using System;
using System.Reflection;
using EFT.Ballistics;
using SPTushonka.Reflection.Patching;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;

namespace Rupture.Ragdolls.Patches;

internal sealed class BodiesImpulsePatch : RupturePatch
{
	private static readonly HookProbe Probe = new HookProbe(nameof(BodiesImpulsePatch));

	protected override MethodBase GetTargetMethod() =>
		Target(typeof(BallisticsCalculator), "Shoot", typeof(EFT.Ballistics.Shot));

	[PatchPostfix]
	private static void Postfix(EFT.Ballistics.Shot shot)
	{
		Probe.Hit();
		try { ShotImpactProcessor.Track(shot); }
		catch (Exception exception) { Probe.Fail(exception); }
	}
}
