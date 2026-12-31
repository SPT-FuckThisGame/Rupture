using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Fika.Core.Networking.LiteNetLib.Utils;

internal static class PacketCompatibilityTests
{
    // Fixture captured from the pre-extraction Release DLL, using the same populated values.
    // Never regenerate it from the bridge to accommodate a failing compatibility assertion.
    private sealed class WireRecord
    {
        public ulong Id { get; set; }
        public string Bytes { get; set; }
    }

    private static object Populate(Type type, int seed = 1, string fieldName = "")
    {
        if (type == typeof(string)) return fieldName == "Session" ? new string('a', 32) : "wire-" + seed;
        if (type == typeof(bool)) return true;
        if (type == typeof(byte)) return (byte)seed;
        if (type == typeof(int)) return seed;
        if (type == typeof(uint)) return (uint)seed;
        if (type == typeof(ulong)) return (ulong)seed;
        if (type == typeof(float)) return seed + 0.25f;
        if (type.IsEnum) return Enum.ToObject(type, 1);
        if (type.IsArray)
        {
            int length = fieldName == "VisualConfiguration" ? 18 : 2;
            // The fixture format tracks the exact current authority configuration count.
            if (fieldName == "VisualConfiguration")
            {
                var core = System.Runtime.Loader.AssemblyLoadContext.Default.Assemblies.Single(a => a.GetName().Name == "Rupture");
                length = (int)core.GetType("Rupture.RuptureConfiguration", true)
                    .GetField("SynchronizedCount", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).GetRawConstantValue();
            }
            var array = Array.CreateInstance(type.GetElementType(), length);
            for (int i = 0; i < length; i++) array.SetValue(Populate(type.GetElementType(), i + 1), i);
            return array;
        }
        // Reflection on their fields would start the game's native library.
        if (type == typeof(UnityEngine.Vector3)) { UnityEngine.Vector3 v = default; v.x = 1.25f; v.y = 2.25f; v.z = 3.25f; return v; }
        if (type == typeof(UnityEngine.Quaternion)) { UnityEngine.Quaternion q = default; q.x = 1.25f; q.y = 2.25f; q.z = 3.25f; q.w = 4.25f; return q; }
        object value = Activator.CreateInstance(type);
        int index = 0;
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
            field.SetValue(value, Populate(field.FieldType, ++index, field.Name));
        return value;
    }

    private static byte[] Serialize(object value)
    {
        var writer = new NetDataWriter();
        ((INetSerializable)value).Serialize(writer);
        return writer.CopyData();
    }

    private static ulong Id(Type type)
    {
        // Use the installed Fika packet processor's identifier implementation.
        return (ulong)typeof(NetPacketProcessor).GetMethod("GetHash", BindingFlags.Instance | BindingFlags.NonPublic)
            .MakeGenericMethod(type).Invoke(new NetPacketProcessor(), null);
    }

    private static IEnumerable<Type> Packets(Assembly assembly) => assembly.GetTypes()
        .Where(t => t.IsValueType && typeof(INetSerializable).IsAssignableFrom(t)).OrderBy(t => t.FullName);

    // Protocol 16 inserts OwnershipEpoch after DeathSequence on the seven ragdoll packets. Their layout
    // therefore differs from the frozen protocol-4 bytes; they are verified as current layouts instead.
    private static bool IsCurrentRagdollLayout(Type type) =>
        type.Namespace == "Rupture.Ragdolls.Classes.Packets" && type.Name.StartsWith("Ragdoll", StringComparison.Ordinal);

    private static void CheckCurrentRagdollLayout(Type type, object wire)
    {
        FieldInfo[] fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public);
        int death = Array.FindIndex(fields, f => f.Name == "DeathSequence");
        if (death < 0 || death + 1 >= fields.Length || fields[death + 1].Name != "OwnershipEpoch" || fields[death + 1].FieldType != typeof(uint))
            throw new Exception("OwnershipEpoch must directly follow DeathSequence: " + type.FullName);
        FieldInfo epoch = type.GetField("OwnershipEpoch");
        uint expectedEpoch = (uint)epoch.GetValue(wire);
        if (expectedEpoch == 0) throw new Exception("Populated ownership epoch is zero: " + type.FullName);

        byte[] bytes = Serialize(wire);
        object other = Populate(type);
        epoch.SetValue(other, expectedEpoch + 1);
        if (Serialize(other).SequenceEqual(bytes)) throw new Exception("Ownership epoch is not serialized: " + type.FullName);

        object decoded = Activator.CreateInstance(type);
        var reader = new NetDataReader(bytes);
        ((INetSerializable)decoded).Deserialize(reader);
        if (reader.AvailableBytes != 0 || !Serialize(decoded).SequenceEqual(bytes))
            throw new Exception("Current layout did not round-trip with full consumption: " + type.FullName);
        if ((uint)epoch.GetValue(decoded) != expectedEpoch)
            throw new Exception("Ownership epoch lost in the wire round-trip: " + type.FullName);

        var toData = type.GetMethods().Single(m => m.Name == "op_Implicit" && m.ReturnType != type);
        var toWire = type.GetMethods().Single(m => m.Name == "op_Implicit" && m.ReturnType == type);
        object data = toData.Invoke(null, new[] { wire });
        if ((uint)data.GetType().GetField("OwnershipEpoch").GetValue(data) != expectedEpoch)
            throw new Exception("Ownership epoch lost converting wire to core data: " + type.FullName);
        object converted = toWire.Invoke(null, new[] { data });
        if ((uint)epoch.GetValue(converted) != expectedEpoch || !Serialize(converted).SequenceEqual(bytes))
            throw new Exception("Core/bridge conversion lost data: " + type.FullName);
        var poses = type.GetField("Poses");
        if (poses != null && !ReferenceEquals(poses.GetValue(wire), poses.GetValue(converted)))
            throw new Exception("Pose conversion copied the snapshot array.");
    }

    internal static void Run(Assembly bridge)
    {
        var records = JsonSerializer.Deserialize<Dictionary<string, WireRecord>>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "FikaProtocol4.json")));
        // Added after protocol 4, so without frozen bytes; and retired with the move to SPT 5.0, which no older release can join.
        var packets = Packets(bridge).Where(t => t.Name is not ("BotSeverPacket" or "DamageContextPacket")).ToArray();
        records.Remove("Rupture.Impacts.RuptureHelloPacket"); records.Remove("Rupture.Impacts.RuptureDamageEnvelope");
        if (!packets.Select(t => t.FullName).SequenceEqual(records.Keys.OrderBy(n => n)))
            throw new Exception("Packet type inventory changed from protocol 4.");
        foreach (var type in packets)
        {
            object wire = Populate(type);
            var expected = records[type.FullName];
            if (IsCurrentRagdollLayout(type))
            {
                if (Id(type) != expected.Id) throw new Exception("Wire identity changed: " + type.FullName);
                CheckCurrentRagdollLayout(type, wire);
                Console.WriteLine("PASS: protocol-4 identifier, protocol-16 ownership-epoch round-trip and data conversion: " + type.Name);
                continue;
            }
            if (Id(type) != expected.Id || Convert.ToBase64String(Serialize(wire)) != expected.Bytes)
                throw new Exception("Wire identity or bytes changed: " + type.FullName);
            object decoded = Activator.CreateInstance(type);
            var reader = new NetDataReader(Convert.FromBase64String(expected.Bytes));
            ((INetSerializable)decoded).Deserialize(reader);
            if (reader.AvailableBytes != 0 || Convert.ToBase64String(Serialize(decoded)) != expected.Bytes)
                throw new Exception("Baseline decode changed: " + type.FullName);
            var toData = type.GetMethods().SingleOrDefault(m => m.Name == "op_Implicit" && m.ReturnType != type);
            if (toData != null)
            {
                object data = toData.Invoke(null, new[] { wire });
                var toWire = type.GetMethods().Single(m => m.Name == "op_Implicit" && m.ReturnType == type);
                object converted = toWire.Invoke(null, new[] { data });
                if (Convert.ToBase64String(Serialize(converted)) != expected.Bytes)
                    throw new Exception("Core/bridge conversion lost data: " + type.FullName);
                var poses = type.GetField("Poses");
                if (poses != null && !ReferenceEquals(poses.GetValue(wire), poses.GetValue(converted)))
                    throw new Exception("Pose conversion copied the snapshot array.");
            }
            Console.WriteLine("PASS: protocol-4 identifier, baseline bytes, decode and data conversion: " + type.Name);
        }
    }
}
