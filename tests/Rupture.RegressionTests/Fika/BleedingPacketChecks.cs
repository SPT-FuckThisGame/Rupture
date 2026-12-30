using System;
using System.Reflection;
using Fika.Core.Networking.LiteNetLib.Utils;

/// <summary>Moved out of BleedingTests until the Fika adapter is built again.</summary>
internal static class BleedingPacketChecks
{
    private static void Check(bool ok, string label) { if (!ok) throw new Exception(label); Console.WriteLine("PASS: " + label); }
    internal static void Run(Assembly bridge)
    {
        Type packet = bridge.GetType("Rupture.Dismemberment.Classes.Packets.BloodStreamPacket", true);
        object value = Activator.CreateInstance(packet); packet.GetField("TriggerKind").SetValue(value, Enum.ToObject(packet.GetField("TriggerKind").FieldType, 6));
        packet.GetField("StreamId").SetValue(value, 77u); packet.GetField("PeakSpeed").SetValue(value, .06f); packet.GetField("Radius").SetValue(value, .0022f);
        var writer = new NetDataWriter(); ((INetSerializable)value).Serialize(writer); object decoded = Activator.CreateInstance(packet);
        var reader = new NetDataReader(writer.CopyData()); ((INetSerializable)decoded).Deserialize(reader);
        Check(reader.AvailableBytes == 0 && Convert.ToByte(packet.GetField("TriggerKind").GetValue(decoded)) == 6 &&
            (float)packet.GetField("PeakSpeed").GetValue(decoded) == .06f, "light-wound trigger and low-pressure profile roundtrip unchanged");
    }
}
