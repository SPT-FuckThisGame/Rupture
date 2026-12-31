using System;
using System.Linq;
using System.Reflection;
using Fika.Core.Networking.LiteNetLib.Utils;
using UnityEngine;

internal static class BotSeverPacketChecks
{
    internal static void Run(Assembly core, Assembly bridge)
    {
        Type dataType = core.GetType("Rupture.Health.BotSeverData", true);
        object data = Activator.CreateInstance(dataType);
        void set(string name, object value) => dataType.GetField(name).SetValue(data, value);
        Type levelType = dataType.GetField("LeftLevel").FieldType;
        Quaternion identity = default; identity.w = 1f;
        set("ProfileId", "bot"); set("PlayerId", 7); set("Revision", 1u); set("PoseSequence", 1u); set("SeveredMask", (byte)1);
        set("LeftLevel", Enum.Parse(levelType, "Distal")); set("RightLevel", Enum.Parse(levelType, "Distal")); set("LeftEvent", 23u); set("RootRotation", identity);
        // Without a pose: validating one uses the game's vector arithmetic, which does not run outside the game.
        set("BonePaths", Array.Empty<string>()); set("Positions", Array.Empty<Vector3>()); set("Rotations", Array.Empty<Quaternion>());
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
            dataType.GetField("LeftLevel").GetValue(received).Equals(Enum.Parse(levelType, "Distal")), "distal state wire roundtrip completely");
        writer.Reset(); ((INetSerializable)packet).Serialize(writer);
        byte[] wire = writer.CopyData(); wire[wire.Length - 1] = 255;
        bool rejected = false;
        try { ((INetSerializable)Activator.CreateInstance(packetType)).Deserialize(new NetDataReader(wire)); }
        catch { rejected = true; }
        Check(rejected, "malformed wire cannot populate an unsafe pose");
    }
}
