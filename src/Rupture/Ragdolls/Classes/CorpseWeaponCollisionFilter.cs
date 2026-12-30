using System.Collections.Generic;
using Rupture.Interop;
using UnityEngine;

namespace Rupture.Ragdolls.Classes;

internal static class CorpseWeaponCollisionFilter
{
	private static readonly WrapperMap<EFT.Interactive.CorpseRagdoll, Rigidbody> PendingWeapons = new WrapperMap<EFT.Interactive.CorpseRagdoll, Rigidbody>();
	private static readonly Il2CppSystem.Collections.Generic.List<Collider> CorpseColliderScratch = new Il2CppSystem.Collections.Generic.List<Collider>(64);
	private static readonly Il2CppSystem.Collections.Generic.List<Collider> WeaponColliderScratch = new Il2CppSystem.Collections.Generic.List<Collider>(16);
	/// <summary>Ragdolls whose weapon pairs are currently ignored through Physics.IgnoreCollision; Restore loops only for these.</summary>
	private static readonly WrapperMap<EFT.Interactive.CorpseRagdoll, bool> IgnoredRagdolls = new WrapperMap<EFT.Interactive.CorpseRagdoll, bool>();

	internal static void Reset()
	{
		PendingWeapons.Clear();
		IgnoredRagdolls.Clear();
		CorpseColliderScratch.Clear();
		WeaponColliderScratch.Clear();
	}

	internal static void Forget(EFT.Interactive.CorpseRagdoll ragdoll)
	{
		if (ragdoll == null) return;
		PendingWeapons.Remove(ragdoll);
		IgnoredRagdolls.Remove(ragdoll);
	}

	internal static void TrackAndIgnore(EFT.Interactive.CorpseRagdoll ragdoll, Rigidbody weaponRigidbody)
	{
		if (ragdoll == null || weaponRigidbody == null)
		{
			return;
		}

		PendingWeapons.Set(ragdoll, weaponRigidbody);
		if (ShadowRagdollWorld.WillTakeWeapon(ragdoll, weaponRigidbody))
		{
			return;
		}
		if (Ignore(ragdoll, weaponRigidbody))
		{
			PendingWeapons.Remove(ragdoll);
		}
	}

	internal static void CompleteAfterRagdollStart(EFT.Interactive.CorpseRagdoll ragdoll)
	{
		if (ragdoll == null)
		{
			return;
		}

		if (!PendingWeapons.TryGetValue(ragdoll, out Rigidbody weaponRigidbody))
		{
			Joint weaponJoint = ragdoll._weaponJoint;
			weaponRigidbody = weaponJoint != null ? weaponJoint.GetComponent<Rigidbody>() : null;
		}
		if (weaponRigidbody != null && ShadowRagdollWorld.WillTakeWeapon(ragdoll, weaponRigidbody))
		{
			// External physics takes the weapon off the hand joint right after the build, so its
			// ignore pairs would be reverted at once. ApplyDeferred restores native parity on failure.
			PendingWeapons.Set(ragdoll, weaponRigidbody);
			return;
		}
		if (Ignore(ragdoll, weaponRigidbody))
		{
			PendingWeapons.Remove(ragdoll);
		}
	}

	/// <summary>
	/// Applies an ignore that was deferred for external physics. Called when the shadow build failed or the rig returned to
	/// native physics while the weapon still hangs on its native hand joint, so native collision parity is kept.
	/// </summary>
	internal static void ApplyDeferred(EFT.Interactive.CorpseRagdoll ragdoll)
	{
		if (ragdoll == null || !PendingWeapons.TryGetValue(ragdoll, out Rigidbody weaponRigidbody))
		{
			return;
		}
		if (Ignore(ragdoll, weaponRigidbody))
		{
			PendingWeapons.Remove(ragdoll);
		}
	}

	internal static void Restore(EFT.Interactive.CorpseRagdoll ragdoll, Rigidbody weaponRigidbody)
	{
		RigidbodySpawner[] spawners = ragdoll?._rigidbodySpawners;
		if (weaponRigidbody == null || spawners == null)
		{
			return;
		}
		PendingWeapons.Remove(ragdoll);
		// Restore only undoes what Ignore applied; a deferred or skipped Ignore leaves nothing to revert.
		if (!IgnoredRagdolls.Remove(ragdoll))
		{
			return;
		}

		WeaponColliderScratch.Clear();
		weaponRigidbody.GetComponentsInChildren(true, WeaponColliderScratch);
		for (int i = 0; i < spawners.Length; i++)
		{
			Rigidbody body = spawners[i]?.Rigidbody;
			if (body == null || body == weaponRigidbody)
			{
				continue;
			}

			CorpseColliderScratch.Clear();
			body.GetComponentsInChildren(true, CorpseColliderScratch);
			for (int corpse = 0; corpse < CorpseColliderScratch.Count; corpse++)
			{
				Collider corpseCollider = CorpseColliderScratch[corpse];
				if (corpseCollider == null || corpseCollider.isTrigger || corpseCollider.attachedRigidbody != body)
				{
					continue;
				}
				for (int weapon = 0; weapon < WeaponColliderScratch.Count; weapon++)
				{
					Collider weaponCollider = WeaponColliderScratch[weapon];
					if (weaponCollider != null && !weaponCollider.isTrigger && weaponCollider != corpseCollider)
					{
						Physics.IgnoreCollision(corpseCollider, weaponCollider, false);
					}
				}
			}
		}
		CorpseColliderScratch.Clear();
		WeaponColliderScratch.Clear();
	}

	private static bool Ignore(EFT.Interactive.CorpseRagdoll ragdoll, Rigidbody weaponRigidbody)
	{
		RigidbodySpawner[] spawners = ragdoll?._rigidbodySpawners;
		if (weaponRigidbody == null || spawners == null || spawners.Length == 0)
		{
			return false;
		}
		for (int i = 0; i < spawners.Length; i++)
		{
			if (spawners[i]?.Rigidbody == weaponRigidbody)
			{
				return false;
			}
		}

		WeaponColliderScratch.Clear();
		weaponRigidbody.GetComponentsInChildren(true, WeaponColliderScratch);
		if (WeaponColliderScratch.Count == 0)
		{
			return false;
		}

		int ignoredPairs = 0;
		for (int i = 0; i < spawners.Length; i++)
		{
			Rigidbody body = spawners[i]?.Rigidbody;
			if (body == null || body == weaponRigidbody)
			{
				continue;
			}

			CorpseColliderScratch.Clear();
			body.GetComponentsInChildren(true, CorpseColliderScratch);
			for (int corpse = 0; corpse < CorpseColliderScratch.Count; corpse++)
			{
				Collider corpseCollider = CorpseColliderScratch[corpse];
				if (corpseCollider == null || corpseCollider.isTrigger || corpseCollider.attachedRigidbody != body)
				{
					continue;
				}

				for (int weapon = 0; weapon < WeaponColliderScratch.Count; weapon++)
				{
					Collider weaponCollider = WeaponColliderScratch[weapon];
					if (weaponCollider != null && !weaponCollider.isTrigger && weaponCollider != corpseCollider)
					{
						Physics.IgnoreCollision(corpseCollider, weaponCollider, true);
						ignoredPairs++;
					}
				}
			}
		}

		CorpseColliderScratch.Clear();
		WeaponColliderScratch.Clear();
		if (ignoredPairs == 0) return false;
		IgnoredRagdolls.Set(ragdoll, true);
		return true;
	}
}
