using System;
using System.Linq;
using System.Reflection;
using Fika.Core.Networking.LiteNetLib.Utils;
using Mono.Cecil;

internal static class ConfigurationHandshakeChecks
{
    private static void Check(bool value, string message)
    { if (!value) throw new Exception(message); Console.WriteLine("PASS: " + message); }

    internal static void Run(Assembly assembly, Assembly bridgeAssembly)
    {
        string[] host = Enumerable.Range(0, (int)assembly.GetType("Rupture.RuptureConfiguration", true)
            .GetField("SynchronizedCount", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).GetRawConstantValue()).Select(i => i.ToString()).ToArray();
        Type helloType = bridgeAssembly.GetType("Rupture.Impacts.RuptureHandshake", true);
        int protocol = (int)bridgeAssembly.GetType("Rupture.Impacts.FikaImpactNetwork", true)
            .GetField("Protocol", BindingFlags.Static | BindingFlags.NonPublic).GetRawConstantValue();
        object hello = Activator.CreateInstance(helloType);
        void Field(string name, object value) => helloType.GetField(name).SetValue(hello, value);
        Field("Protocol", protocol); Field("Version", assembly.GetName().Version.ToString(3)); Field("Session", new string('a', 32));
        Field("ConfigurationRevision", 2u); Field("VisualConfiguration", host);
        var writer = new NetDataWriter(); helloType.GetMethod("Write").Invoke(hello, new object[] { writer });
        var reader = new NetDataReader(writer.CopyData());
        object received = helloType.GetMethod("Read").Invoke(null, new object[] { reader });
        Check(reader.AvailableBytes == 0 && ((string[])helloType.GetField("VisualConfiguration").GetValue(received)).SequenceEqual(host) &&
            (uint)helloType.GetField("ConfigurationRevision").GetValue(received) == 2u,
            "versioned authority hello roundtrips its bounded visual snapshot");
        writer.Reset(); writer.Put(protocol); writer.Put(assembly.GetName().Version.ToString(3)); writer.Put(new string('a', 32)); writer.Put(false); writer.Put(1u); writer.Put((byte)255);
        bool rejected = false;
        try { helloType.GetMethod("Read").Invoke(null, new object[] { new NetDataReader(writer.CopyData()) }); }
        catch (TargetInvocationException exception) when (exception.InnerException is FormatException) { rejected = true; }
        Check(rejected, "oversized configuration counts are rejected before array allocation");

        using var core = AssemblyDefinition.ReadAssembly(assembly.Location);
        using var bridge = AssemblyDefinition.ReadAssembly(bridgeAssembly.Location);
        var network = bridge.MainModule.GetType("Rupture.Impacts.FikaImpactNetwork");
        string[] Calls(string method) => network.Methods.Single(m => m.Name == method).Body.Instructions
            .Select(i => i.Operand).OfType<MethodReference>().Select(m => m.Name).ToArray();
        Check(Calls("ValidateHandshake").Contains("ApplyHostVisuals") && Calls("ReceiveHandshake").Contains("get_IsNetworkAuthority") &&
            Calls("Update").Contains("BroadcastConfiguration") && Calls("BroadcastConfiguration").Contains("Invoke") && Calls("Reset").Contains("RestoreLocal"),
            "compiled handshake, host broadcasts and disconnect reset use the visual configuration path");
    }
}
