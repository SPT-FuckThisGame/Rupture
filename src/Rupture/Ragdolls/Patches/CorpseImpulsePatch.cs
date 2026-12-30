using System;
using System.Reflection;
using EFT.Interactive;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;

namespace Rupture.Ragdolls.Patches;

/// <summary>
/// EFT's one push on a corpse body. The native code calls AddForceAtPosition on the engine directly, so no hook on
/// <see cref="Rigidbody"/> sees it; the force is read here and handed to the simulated copy of the body.
/// </summary>
internal sealed class CorpseImpulsePatch : RupturePatch
{
	private struct StockImpulse
	{
		internal Rigidbody Body;
		internal Vector3 Force, Point;
		internal LethalImpulseExperiment.Record Record;
	}

	private static readonly HookProbe Probe = new HookProbe(nameof(CorpseImpulsePatch));

	protected override MethodBase GetTargetMethod() => Target(typeof(CorpseRagdoll), "TryToApplyImpulse");

	[PatchPrefix]
	private static bool Prefix(CorpseRagdoll __instance, out StockImpulse __state)
	{
		Probe.Hit();
		__state = default;
		try
		{
			if (!__instance._hasImpulse) return true;
			Rigidbody body = __instance._impulseRigidbodySpawner.Rigidbody;
			Vector3 direction = __instance._impulseDirection, point = __instance._impulsePoint;
			float thrust = __instance._impulseThrust;
			if (!LethalImpulseExperiment.BeforeStock(__instance, body, direction, point, thrust, out LethalImpulseExperiment.Record record))
			{
				// Held back: consume it as the skipped original would have.
				__instance._hasImpulse = false;
				return false;
			}
			__state = new StockImpulse { Body = body, Force = direction * thrust, Point = point, Record = record };
		}
		catch (Exception exception) { Probe.Fail(exception); }
		return true;
	}

	[PatchPostfix]
	private static void Postfix(StockImpulse __state, bool __runOriginal)
	{
		if (__state.Body == null || !__runOriginal) return;
		try
		{
			Forward(__state.Body, __state.Force, __state.Point);
			LethalImpulseExperiment.AfterStock(__state.Record, true);
		}
		catch (Exception exception) { Probe.Fail(exception); }
	}

	/// <summary>Repeats a push on a native corpse body, at a world point, on its simulated copy.</summary>
	internal static void Forward(Rigidbody body, Vector3 force, Vector3 point) =>
		ShadowRagdollWorld.RedirectForce(body, ShadowForceOperation.AddForceAtPosition, force,
			body.transform.InverseTransformPoint(point), 0f, 0f, 0f, ForceMode.Impulse);
}
