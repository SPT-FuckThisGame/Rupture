using System;
using System.Linq;
using System.Reflection;
using Mono.Cecil;

/// <summary>Bridge halves of the death lifecycle tests, moved here until the Fika adapter is built again.</summary>
internal static class DeathImpactReconcileChecks
{
    private static void Check(bool value, string name)
    {
        if (!value) throw new Exception("FAIL: " + name);
        Console.WriteLine("PASS: " + name);
    }

    internal static void Run(Assembly bridge)
    {
        using var module = AssemblyDefinition.ReadAssembly(bridge.Location);
        var reconcileCalls = module.MainModule.GetType("Rupture.Impacts.FikaImpactNetwork")
            .Methods.Single(m => m.Name == "TryApply").Body.Instructions
            .Select(i => i.Operand).OfType<MethodReference>().ToArray();
        int bindOwner = Array.FindLastIndex(reconcileCalls, m => m.Name == "TryGetInteractionTarget");
        Check(bindOwner >= 0 && bindOwner < Array.FindIndex(reconcileCalls, m => m.Name == "ApplyDeath"),
            "Fika owner death reconciliation exercises target binding before death registration");
        Check(module.MainModule.GetType("Rupture.Fika.FikaRuntime").Methods.Single(m => m.Name == "IsDowned").Body.Instructions
            .Any(i => i.Operand is MethodReference m && m.Name == "get_Downed" && m.DeclaringType.FullName == "Fika.Core.Main.Players.FikaPlayer"),
            "adapter reads baseline Fika downed state");
        Check(typeof(Fika.Core.Main.Players.FikaPlayer).GetProperty("Downed")?.PropertyType == typeof(bool), "Fika downed ABI exists");
    }
}
