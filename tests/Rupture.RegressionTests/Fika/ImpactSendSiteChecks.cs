using System;
using System.Linq;
using System.Reflection;
using Mono.Cecil;
using Fika.Core.Networking.Packets.Player.Common.SubPackets;

/// <summary>Bridge half of ImpactAbiTests, moved here until the Fika adapter is built again.</summary>
internal static class ImpactSendSiteChecks
{
    private static void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }
    internal static void Run(Assembly bridgeAssembly)
    {
        using var fika = AssemblyDefinition.ReadAssembly(typeof(DamagePacket).Assembly.Location);
        using var bridge = AssemblyDefinition.ReadAssembly(bridgeAssembly.Location);
        var network = bridge.MainModule.GetType("Rupture.Impacts.FikaImpactNetwork");
        var send = network.Methods.Single(m => m.Name == "SendDamage");
        string[] types = { "ObservedPlayer", "FikaPlayer", "FikaBot" };
        var sites = fika.MainModule.Types.Where(t => types.Contains(t.Name)).SelectMany(t => t.Methods)
            .Where(m => m.HasBody).SelectMany(m => m.Body.Instructions.Select(i => (Method: m, Instruction: i)))
            .Where(p => p.Instruction.Operand is GenericInstanceMethod method && method.Name == "SendPlayerPacket" &&
                method.DeclaringType.FullName == "Fika.Core.Networking.IFikaNetworkManager" &&
                method.GenericArguments.Count == 1 && method.GenericArguments[0].Name == "DamagePacket").ToArray();
        Check(sites.Length > 0 && sites.Any(p => p.Method.DeclaringType.Name == "ObservedPlayer" && p.Method.Name == "ApplyShot") &&
            sites.Any(p => p.Method.Name == "ApplyClientShot"), "installed Fika ballistic damage send sites are present");
        foreach (var site in sites)
        {
            var original = (GenericInstanceMethod)site.Instruction.Operand;
            Check(original.HasThis && send.IsStatic && original.Parameters.Count + 1 == send.Parameters.Count &&
                send.Parameters[0].ParameterType.FullName == original.DeclaringType.FullName &&
                send.Parameters[1].ParameterType.FullName == "Fika.Core.Networking.Packets.Player.Common.SubPackets.DamagePacket&" &&
                send.Parameters[1].IsIn && send.Parameters[2].ParameterType.FullName == "System.Int32" &&
                original.Parameters.Skip(1).Select(p => p.ParameterType.FullName).SequenceEqual(send.Parameters.Skip(2).Select(p => p.ParameterType.FullName)),
                "stack-compatible Fika envelope hook: " + site.Method.DeclaringType.Name + "." + site.Method.Name);
        }
        var receive = network.Methods.Single(m => m.Name == "ReceiveDamage");
        Check(receive.Body.Instructions.Count(i => i.Operand is MethodReference m && m.Name == "Execute" && m.DeclaringType.Name == "DamagePacket") == 1 &&
            !receive.Body.Instructions.Any(i => i.Operand is MethodReference m && (m.Name == "ApplyDamageInfo" || m.Name == "HandleDamagePacket")), "envelope invokes stock packet execution at one site, without direct damage reapplication");
    }
}
