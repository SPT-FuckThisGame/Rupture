using System;
using System.Linq;
using System.Reflection;
using Fika.Core.Networking.LiteNetLib.Utils;
using UnityEngine;

/// <summary>Moved out of BotSeverTests until the Fika adapter is built again.</summary>
internal static class BotSeverPacketChecks
{
    internal static void Run(Assembly bridge, Type dataType, Type levelType, object data, Action<string, object> set)
    {
        void Check(bool condition, string label)
        { if (!condition) throw new Exception("Living sever: " + label); Console.WriteLine("PASS: living sever " + label); }
        Type packetType = bridge.GetType("Rupture.Impacts.BotSeverPacket", true);
        object packet = Activator.CreateInstance(packetType);
        packetType.GetField("Session").SetValue(packet, new string('a', 32)); packetType.GetField("Data").SetValue(packet, data);
        var writer = new NetDataWriter(); ((INetSerializable)packet).Serialize(writer);
        object decoded = Activator.CreateInstance(packetType); var reader = new NetDataReader(writer.CopyData());
        ((INetSerializable)decoded).Deserialize(reader);
        object received = packetType.GetField("Data").GetValue(decoded);
        Check(reader.AvailableBytes == 0 && (byte)dataType.GetField("SeveredMask").GetValue(received) == 1 &&
            ((string[])dataType.GetField("BonePaths").GetValue(received)).Single() == "Bip001 Pelvis" &&
            dataType.GetField("LeftLevel").GetValue(received).Equals(Enum.Parse(levelType, "Distal")), "distal state and pose wire roundtrip completely");
        set("BonePaths", Array.Empty<string>()); set("Positions", Array.Empty<Vector3>()); set("Rotations", Array.Empty<Quaternion>());
        packetType.GetField("Data").SetValue(packet, data); writer.Reset(); ((INetSerializable)packet).Serialize(writer);
        byte[] wire = writer.CopyData(); wire[wire.Length - 1] = 255;
        bool rejected = false;
        try { ((INetSerializable)Activator.CreateInstance(packetType)).Deserialize(new NetDataReader(wire)); }
        catch { rejected = true; }
        Check(rejected, "malformed wire cannot populate an unsafe pose");
    }
}
