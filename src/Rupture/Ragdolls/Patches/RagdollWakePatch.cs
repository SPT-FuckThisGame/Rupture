using System;
using System.Reflection;
using SPTushonka.Reflection.Patching;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;

namespace Rupture.Ragdolls.Patches;

internal sealed class RagdollWakePatch : RupturePatch
{
	private static readonly HookProbe Probe = new HookProbe(nameof(RagdollWakePatch));

	// The game has no caller of its own; this serves mods that wake a corpse.
	protected override MethodBase GetTargetMethod() =>
		Target(typeof(EFT.Interactive.CorpseRagdoll), nameof(EFT.Interactive.CorpseRagdoll.WakeUp));

	[PatchPostfix]
	private static void Postfix(EFT.Interactive.CorpseRagdoll __instance)
	{
		Probe.Hit();
		try { ShadowRagdollWorld.WakeFromNative(__instance); }
		catch (Exception exception) { Probe.Fail(exception); }
	}
}
