using System;
using Fika.Core.Networking.LiteNetLib.Utils;
using UnityEngine;

namespace Rupture.Ragdolls.Classes.Packets;

/// <summary>Wire form of <see cref="RagdollJointReferenceData"/> (protocol 18).</summary>
public struct RagdollJointReferencePacket : INetSerializable
{
	public int PlayerId;
	public string ProfileId;
	public uint DeathSequence;
	public uint OwnershipEpoch;
	public Quaternion[] Rotations;

	public void Serialize(NetDataWriter writer)
	{
		writer.Put(PlayerId);
		writer.Put(ProfileId ?? string.Empty);
		writer.Put(DeathSequence);
		writer.Put(OwnershipEpoch);
		writer.PutUnmanagedArray(Rotations ?? Array.Empty<Quaternion>());
	}

	public void Deserialize(NetDataReader reader)
	{
		PlayerId = reader.GetInt();
		ProfileId = reader.GetString();
		DeathSequence = reader.GetUInt();
		OwnershipEpoch = reader.GetUInt();
		Rotations = reader.GetUnmanagedArray<Quaternion>();
	}

	public static implicit operator RagdollJointReferenceData(RagdollJointReferencePacket value) => new RagdollJointReferenceData
	{
		PlayerId = value.PlayerId,
		ProfileId = value.ProfileId,
		DeathSequence = value.DeathSequence,
		OwnershipEpoch = value.OwnershipEpoch,
		Rotations = value.Rotations,
	};

	public static implicit operator RagdollJointReferencePacket(RagdollJointReferenceData value) => new RagdollJointReferencePacket
	{
		PlayerId = value.PlayerId,
		ProfileId = value.ProfileId,
		DeathSequence = value.DeathSequence,
		OwnershipEpoch = value.OwnershipEpoch,
		Rotations = value.Rotations,
	};
}
