using System;
using System.Reflection;
using EFT.Interactive;
using Il2CppInterop.Runtime;
using SPTushonka.Reflection.Patching;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;

namespace Rupture.Ragdolls.Patches;

// SPT0003: the compiled body is shared with CorpseRagdollTest and no unshared caller exists, so the instance is checked.
#pragma warning disable SPT0003
internal sealed class CorpseSleepPatch : RupturePatch
{
	private static readonly HookProbe Probe = new HookProbe(nameof(CorpseSleepPatch));

	protected override MethodBase GetTargetMethod() =>
		Target(typeof(Corpse), nameof(Corpse.CheckCorpseIsStill), typeof(bool), typeof(float));

	[PatchPostfix]
	private static void Postfix(Corpse __instance, bool sleeping, float timePass, ref bool __result)
	{
		Probe.Hit();
		try
		{
			// The wrapper is typed as Corpse whatever the object is; only the native class tells.
			if (!IL2CPP.il2cpp_class_is_assignable_from(Il2CppClassPointerStore<Corpse>.NativeClassPtr,
				IL2CPP.il2cpp_object_get_class(__instance.Pointer))) return;
			__result = RagdollCoordinator.ShouldStop(__instance, __result, sleeping, timePass);
		}
		catch (Exception exception) { Probe.Fail(exception); }
	}
}
#pragma warning restore SPT0003
