using EFT;
using Fika.Core.Networking.LiteNetLib.Utils;
using UnityEngine;

namespace Rupture.Impacts;

/// <summary>
/// The momentum behind one hit, sent right before Fika's damage packet for it. <see cref="VictimId"/> and the exact hit
/// point tie the two together on the machine that applies the damage.
/// </summary>
internal struct DamageContextPacket : INetSerializable
{
    public string Session;
    public uint Sequence;
    public int VictimId;
    public Vector3 Point;
    public ImpactSample Sample;
    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Session); writer.Put(Sequence); writer.Put(VictimId); writer.PutUnmanaged(Point); Sample.Serialize(writer);
    }
    public void Deserialize(NetDataReader reader)
    {
        Session = reader.GetString(32); Sequence = reader.GetUInt(); VictimId = reader.GetInt(); Point = reader.GetUnmanaged<Vector3>(); Sample.Deserialize(reader);
    }
}

internal enum ImpactStateOperation : byte { Death = 1, Corpse = 2 }
internal struct RuptureImpactStatePacket : INetSerializable
{
    public string Session;
    public uint Sequence;
    public ImpactStateOperation Operation;
    public string ProfileId;
    public int PlayerId;
    public uint DeathSequence;
    public EBodyPart Part;
    public EBodyPartColliderType ColliderType;
    public EDamageType DamageType;
    public float Damage;
    public float Penetration;
    public Vector3 Point;
    public Vector3 Direction;
    public Vector3 MasterOrigin;
    public ImpactSample Sample;
    public float LeftArm, RightArm, LeftLeg, RightLeg;
    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Session); writer.Put(Sequence); writer.Put((byte)Operation); writer.Put(ProfileId); writer.Put(PlayerId);
        writer.Put(DeathSequence); writer.Put((byte)Part); writer.Put((int)ColliderType); writer.Put((int)DamageType);
        writer.Put(Damage); writer.Put(Penetration); writer.PutUnmanaged(Point); writer.PutUnmanaged(Direction); Sample.Serialize(writer);
        writer.Put(LeftArm); writer.Put(RightArm); writer.Put(LeftLeg); writer.Put(RightLeg);
        writer.PutUnmanaged(MasterOrigin);
    }
    public void Deserialize(NetDataReader reader)
    {
        Session = reader.GetString(32); Sequence = reader.GetUInt(); Operation = (ImpactStateOperation)reader.GetByte();
        ProfileId = reader.GetString(128); PlayerId = reader.GetInt(); DeathSequence = reader.GetUInt();
        Part = (EBodyPart)reader.GetByte(); ColliderType = (EBodyPartColliderType)reader.GetInt(); DamageType = (EDamageType)reader.GetInt();
        Damage = reader.GetFloat(); Penetration = reader.GetFloat(); Point = reader.GetUnmanaged<Vector3>(); Direction = reader.GetUnmanaged<Vector3>();
        Sample.Deserialize(reader); LeftArm = reader.GetFloat(); RightArm = reader.GetFloat(); LeftLeg = reader.GetFloat(); RightLeg = reader.GetFloat();
        MasterOrigin = reader.GetUnmanaged<Vector3>();
    }
}
