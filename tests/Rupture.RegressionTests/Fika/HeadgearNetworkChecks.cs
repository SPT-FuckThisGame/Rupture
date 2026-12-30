using System;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using Fika.Core.Main.ClientClasses;
using Fika.Core.Main.ObservedClasses;
using Fika.Core.Main.Players;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.Generic.SubPackets;
using Mono.Cecil;

/// <summary>Bridge half of HeadgearDiagnosticsTests, moved here until the Fika adapter is built again.</summary>
internal static class HeadgearNetworkChecks
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static void Check(bool ok, string message)
    { if (!ok) throw new Exception(message); Console.WriteLine("PASS: " + message); }
    internal static void Run(Assembly core, Assembly bridge)
    {
        CorpseInventoryRootTests.Run(core, bridge);
        var receive = typeof(FikaClient).GetMethod("HandleInventoryPacket", Flags);
        Check(receive?.GetParameters().Length == 2 && receive.GetParameters()[0].ParameterType == typeof(InventoryPacket).MakeByRefType() &&
            receive.GetParameters()[0].IsIn && receive.GetParameters()[0].Name == "packet" &&
            receive.GetParameters()[1].ParameterType == typeof(FikaPlayer),
            "installed Fika readonly inventory receive observer signature");
        var convert = typeof(ObservedInventoryController).GetMethods(Flags).Single(m => m.Name.EndsWith(".CreateOperationFromDescriptor"));
        Check(convert.ReturnType.FullName == "Diz.LanguageExtensions.OperationCreationResult" && convert.GetParameters()[0].Name == "descriptor",
            "installed Fika conversion observer signature");
        Check(typeof(ObservedPlayer).GetMethod("SetInventory", Flags) != null &&
            typeof(ClientInventoryOperationHandler).GetMethod("ReceiveStatusFromServer", Flags)?.GetParameters()[0].Name == "serverStatus",
            "installed inventory replacement and rejection observers resolve");
        using var adapter = AssemblyDefinition.ReadAssembly(bridge.Location);
        var network = adapter.MainModule.GetType("Rupture.Fika.HeadgearNetworkDiagnostics");
        Check(network.Methods.Single(m => m.Name == "Receive").Body.Instructions.Select(i => i.Operand)
            .OfType<MethodReference>().Any(m => m.Name == "ObserveReplicatedThrow"),
            "Fika receive marks equipped corpse headgear before inventory removal");
        Check(network.Methods.Where(m => new[] { "Receive", "Converted", "Status", "ConversionException", "Replacing", "Replaced" }.Contains(m.Name))
            .All(m => m.ReturnType.FullName == "System.Void" && m.Parameters.All(p => !p.ParameterType.IsByReference || p.IsIn)),
            "Fika headgear observers do not suppress calls or replace packets/results");
    }
}
