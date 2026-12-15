using UnityEngine;

namespace Rupture.Ragdolls.Classes.Packets;

/// <summary>
/// World rotations of the authority rig's core bodies (by core-body index) when it captured its joints. Joint limits are
/// centred on that pose, so a client builds its own corpse joints from it instead of from its locally animated death pose.
/// A zero quaternion marks a core body the authority did not have.
/// </summary>
public struct RagdollJointReferenceData
{
	public int PlayerId;
	public string ProfileId;
	public uint DeathSequence;
	public uint OwnershipEpoch;
	public Quaternion[] Rotations;
}
