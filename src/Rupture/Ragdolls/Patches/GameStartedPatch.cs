using System;
using System.Reflection;
using EFT;
using SPTushonka.Reflection.Patching;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;

namespace Rupture.Ragdolls.Patches;

internal sealed class GameStartedPatch : RupturePatch
{
	private static readonly HookProbe Probe = new HookProbe(nameof(GameStartedPatch));

	protected override MethodBase GetTargetMethod() => Target(typeof(GameWorld), "OnGameStarted");

	[PatchPostfix]
	private static void Postfix()
	{
		Probe.Hit();
		try
		{
			RagdollCoordinator.Reset();
			ShotImpactProcessor.Reset();
			ShadowRagdollWorld.OnGameStarted();
		}
		catch (Exception exception) { Probe.Fail(exception); }
	}
}
