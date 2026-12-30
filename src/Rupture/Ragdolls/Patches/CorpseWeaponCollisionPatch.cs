using System;
using System.Reflection;
using EFT;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;

namespace Rupture.Ragdolls.Patches;

internal sealed class CorpseWeaponCollisionPatch : RupturePatch
{
	private static readonly HookProbe Probe = new HookProbe(nameof(CorpseWeaponCollisionPatch));

	protected override MethodBase GetTargetMethod() =>
		Target(typeof(EFT.Interactive.CorpseRagdoll), "AttachWeapon", typeof(Rigidbody), typeof(GameObject),
			typeof(PlayerBones), typeof(TransformLinks), typeof(bool), typeof(Vector3));

	[PatchPostfix]
	private static void Postfix(EFT.Interactive.CorpseRagdoll __instance, Rigidbody weaponRigidbody)
	{
		Probe.Hit();
		try
		{
			CorpseWeaponCollisionFilter.TrackAndIgnore(__instance, weaponRigidbody);
			ShadowRagdollWorld.AttachLateWeapon(__instance, weaponRigidbody);
		}
		catch (Exception exception) { Probe.Fail(exception); }
	}
}
