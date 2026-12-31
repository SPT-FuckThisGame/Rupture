using System;
using System.Collections.Generic;
using System.Reflection;
using Fika.Core.Networking.LiteNetLib.Utils;
using EFT;
using UnityEngine;

internal static class ImpactWireTests
{
    private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static void Set(object value, string field, object data) => value.GetType().GetField(field).SetValue(value,data);
    private static object Get(object value, string field) => value.GetType().GetField(field).GetValue(value);
    private static void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }
    private static object Roundtrip(object value)
    {
        NetDataWriter writer = new NetDataWriter(); ((INetSerializable)value).Serialize(writer);
        object result = Activator.CreateInstance(value.GetType());
        NetDataReader reader = new NetDataReader(writer.CopyData()); ((INetSerializable)result).Deserialize(reader);
        Check(reader.AvailableBytes == 0, "packet consumes its exact wire payload: " + value.GetType().Name);
        return result;
    }
    // The constructor of the game's Vector3 is native code.
    private static Vector3 Vector(float x, float y, float z) { Vector3 value = default; value.x = x; value.y = y; value.z = z; return value; }
    internal static void Run(Assembly assembly)
    {
        string session = new string('a',32);
        Type network = assembly.GetType("Rupture.Impacts.FikaImpactNetwork",true);
        MethodInfo compatible = network.GetMethod("Compatible",Flags);
        string release = assembly.GetName().Version.ToString(3);
        Check((bool)compatible.Invoke(null,new object[] {21,release}) && !(bool)compatible.Invoke(null,new object[] {20,release}) &&
            !(bool)compatible.Invoke(null,new object[] {21,release + "-mismatch"}) && !(bool)compatible.Invoke(null,new object[] {20,"1.8.0"}),
            "protocol and release mismatches are rejected, including the last SPT 4.1 release");
        MethodInfo accept = network.GetMethod("AcceptSequence",Flags);
        MethodInfo totalValid = network.GetMethod("TotalValid",Flags);
        Check((bool)totalValid.Invoke(null,new object[] {24f}) && (bool)totalValid.Invoke(null,new object[] {120f}) &&
            !(bool)totalValid.Invoke(null,new object[] {121f}) && !(bool)totalValid.Invoke(null,new object[] {float.NaN}),
            "death snapshots accept configurable momentum totals within the supported bound");
        var seen = new Dictionary<string,uint>();
        Check((bool)accept.Invoke(null,new object[] {seen,session,1u}) && !(bool)accept.Invoke(null,new object[] {seen,session,1u}) &&
            (bool)accept.Invoke(null,new object[] {seen,session,3u}) && !(bool)accept.Invoke(null,new object[] {seen,session,2u}), "a packet is accepted once and never after a newer one");
        object sample = Activator.CreateInstance(assembly.GetType("Rupture.Impacts.ImpactSample",true));
        Set(sample,"Projectile",77UL); Set(sample,"MassGrams",4f); Set(sample,"Speed",900f); Set(sample,"Diameter",5.56f); Set(sample,"FireIndex",12); Set(sample,"Caliber","Caliber556x45NATO");
        Set(sample,"MasterOrigin",Vector(-12,0.25f,23));
        Set(sample,"HasMasterOrigin",true);
        object context = Activator.CreateInstance(assembly.GetType("Rupture.Impacts.DamageContextPacket",true));
        Set(context,"Session",session); Set(context,"Sequence",5u); Set(context,"VictimId",17); Set(context,"Point",Vector(2.1f,3.2f,4.3f)); Set(context,"Sample",sample);
        object copy = Roundtrip(context);
        Vector3 fragmentOrigin = (Vector3)Get(Get(copy,"Sample"),"MasterOrigin");
        Check(fragmentOrigin.x == -12f && fragmentOrigin.y == 0.25f && fragmentOrigin.z == 23f && (bool)Get(Get(copy,"Sample"),"HasMasterOrigin") &&
            (float)Get(Get(copy,"Sample"),"Speed") == 900f && (string)Get(Get(copy,"Sample"),"Caliber") == "Caliber556x45NATO",
            "the hit context preserves momentum and the launch origin of a fragment");
        Vector3 contextPoint = (Vector3)Get(copy,"Point");
        Check((int)Get(copy,"VictimId") == 17 && contextPoint.x == 2.1f && contextPoint.y == 3.2f && contextPoint.z == 4.3f,
            "victim and hit point survive transport exactly, since they identify the damage packet");
        object head = Activator.CreateInstance(assembly.GetType("Rupture.Dismemberment.Classes.Packets.HeadWoundPacket", true));
        Set(head, "PlayerId", 17); Set(head, "ProfileId", "victim"); Set(head, "DeathSequence", 9u);
        Set(head, "EventSequence", 11u); Set(head, "WoundOrdinal", (byte)16); Set(head, "IsLethal", false);
        Set(head, "EntryLocal", Vector(0.01f, 0.02f, -0.1f)); Set(head, "DirectionLocal", Vector(0, 0, 1));
        object headCopy = Roundtrip(head);
        Check((byte)Get(headCopy, "WoundOrdinal") == 16 && !(bool)Get(headCopy, "IsLethal") &&
            (uint)Get(headCopy, "DeathSequence") == 9u && ((Vector3)Get(headCopy, "EntryLocal")).x == 0.01f,
            "post-mortem packet preserves ordinal, local trajectory and corpse generation");
        Set(head, "IsLethal", true); Set(head, "WoundOrdinal", (byte)1);
        Check((bool)Get(Roundtrip(head), "IsLethal"), "lethal packet retains blood-stream ownership");
        object state = Activator.CreateInstance(assembly.GetType("Rupture.Impacts.RuptureImpactStatePacket",true));
        Set(state,"Session",session); Set(state,"Sequence",6u); Set(state,"ProfileId","victim"); Set(state,"PlayerId",17);
        Set(state,"Sample",sample); Set(state,"LeftArm",10.8f); Set(state,"RightLeg",3.6f); Set(state,"DeathSequence",9u);
        Set(state,"Penetration",37f); Set(state,"Part",EBodyPart.Head);
        Set(state,"Point",Vector(4,5,6)); Set(state,"MasterOrigin",Vector(-12,0.25f,23));
        object stateCopy = Roundtrip(state);
        Check((float)Get(stateCopy,"Penetration") == 37f && (EBodyPart)Get(stateCopy,"Part") == EBodyPart.Head, "corpse head requests preserve collision penetration");
        Check((float)Get(stateCopy,"LeftArm") == 10.8f && (float)Get(stateCopy,"RightLeg") == 3.6f && (uint)Get(stateCopy,"DeathSequence") == 9u,
            "death handoff preserves independent limb totals and corpse generation");
        Vector3 origin = (Vector3)Get(stateCopy,"MasterOrigin");
        Vector3 hit = (Vector3)Get(stateCopy,"Point");
        Check(origin.x == -12f && origin.y == 0.25f && origin.z == 23f && hit.x == 4f && hit.y == 5f && hit.z == 6f,
            "death handoff preserves the blast center separately from the victim hit point");
    }
}
