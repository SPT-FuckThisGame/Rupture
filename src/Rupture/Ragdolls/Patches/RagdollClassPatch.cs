using System;
using System.Reflection;
using SPTushonka.Reflection.Patching;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;

namespace Rupture.Ragdolls.Patches;

internal sealed class RagdollClassPatch : RupturePatch
{
	private static readonly HookProbe Probe = new HookProbe(nameof(RagdollClassPatch));

	protected override MethodBase GetTargetMethod() => Target(typeof(EFT.Interactive.CorpseRagdoll), "Start");

	[PatchPostfix]
	private static void Postfix(EFT.Interactive.CorpseRagdoll __instance)
	{
		Probe.Hit();
		try
		{
			RagdollCoordinator.RegisterNativeRagdoll(__instance);
			LethalImpulseExperiment.Bind(__instance);
			CorpseWeaponCollisionFilter.CompleteAfterRagdollStart(__instance);
		}
		catch (Exception exception) { Probe.Fail(exception); }
	}
}
