using System;
using System.Reflection;
using EFT.Interactive;
using SPTushonka.Reflection.Patching;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;

namespace Rupture.Ragdolls.Patches;

internal sealed class ObservedCorpseSleepPatch : RupturePatch
{
	private static readonly HookProbe Probe = new HookProbe(nameof(ObservedCorpseSleepPatch));

	protected override MethodBase GetTargetMethod() =>
		Target(typeof(ObservedCorpse), nameof(ObservedCorpse.CheckCorpseIsStill), typeof(bool), typeof(float));

	[PatchPostfix]
	private static void Postfix(ObservedCorpse __instance, bool sleeping, float timePass, ref bool __result)
	{
		Probe.Hit();
		try { __result = RagdollCoordinator.ShouldStop(__instance, __result, sleeping, timePass); }
		catch (Exception exception) { Probe.Fail(exception); }
	}
}
