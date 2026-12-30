using System;
using System.Reflection;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;

namespace Rupture.Ragdolls.Patches;

internal sealed class HelmetThrowPhysicsPatch : RupturePatch
{
	private static readonly HookProbe Probe = new HookProbe(nameof(HelmetThrowPhysicsPatch));

	protected override MethodBase GetTargetMethod() =>
		Target(typeof(GameWorld), "ThrowItem", typeof(Item), typeof(IPlayer), typeof(Vector3), typeof(Quaternion),
			typeof(Vector3), typeof(Vector3), typeof(bool), typeof(bool), typeof(float));

	[PatchPrefix]
	private static void Prefix(Item item, ref Vector3 velocity, ref Vector3 angularVelocity, out bool __state)
	{
		Probe.Hit();
		__state = false;
		try
		{
			if (LethalHeadgearDetach.TryConsume(item, out Vector3 lethalVelocity, out Vector3 lethalAngularVelocity))
			{
				velocity = lethalVelocity;
				angularVelocity = lethalAngularVelocity;
				__state = true;
			}
		}
		catch (Exception exception) { Probe.Fail(exception); }
	}

	[PatchPostfix]
	private static void Postfix(Item item, IPlayer player, LootItem __result, bool __state)
	{
		try
		{
			try { HeadgearDiagnostics.WorldCreated(item, __result); }
			catch (Exception error) { HeadgearDiagnostics.ObserverFailure(error); }
			bool replicated = LethalHeadgearDetach.ConsumeReplicatedThrow(item);
			if (__state || replicated) HeadgearPhysicsLifetime.Track(__result);
			if (!__state || __result == null || __result.RigidBody == null)
			{
				return;
			}
			Rigidbody helmetBody = __result.RigidBody;
			helmetBody.useGravity = true;
			helmetBody.isKinematic = false;
			helmetBody.WakeUp();

			// EFT's StartPhysics owns both support registration and its stop worker.
			// Do not add a standalone registration without the matching lifecycle.

			if (player is Player concretePlayer)
			{
				var helmetColliders = __result.GetComponentsInChildren<Collider>(true);
				var corpseColliders = concretePlayer.GetComponentsInChildren<Collider>(true);
				for (int helmet = 0; helmet < helmetColliders.Length; helmet++)
				{
					Collider helmetCollider = helmetColliders[helmet];
					if (helmetCollider == null || helmetCollider.isTrigger)
					{
						continue;
					}
					for (int corpse = 0; corpse < corpseColliders.Length; corpse++)
					{
						Collider corpseCollider = corpseColliders[corpse];
						if (corpseCollider != null && !corpseCollider.isTrigger && corpseCollider != helmetCollider)
						{
							Physics.IgnoreCollision(helmetCollider, corpseCollider, true);
						}
					}
				}
			}
		}
		catch (Exception exception) { Probe.Fail(exception); }
	}
}
