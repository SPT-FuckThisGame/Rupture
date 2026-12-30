using System;
using System.Linq;
using System.Reflection;
using Mono.Cecil;

internal static class ImpactAbiTests
{
    private static void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }
    internal static void Run(Assembly plugin)
    {
        using var rupture = AssemblyDefinition.ReadAssembly(plugin.Location);
        using var game = Binaries.ReadGame();
        var lookup = rupture.MainModule.GetType("Rupture.Ragdolls.Classes.RagdollCoordinator").Methods.Single(m => m.Name == "TryGetBoundInteractionTarget");
        Check(!lookup.Body.Instructions.Any(i => i.Operand is MethodReference m && (m.Name == "GetStateForCorpse" || m.Name == "BindStateToCorpse")),
            "pending hits neither restore nor rebind retired corpses");
        // Harmony injects these arguments by name.
        foreach (string name in new[] { "EFT.GameWorld", "EFT.ClientGameWorld" })
            Check(game.MainModule.GetType(name).Methods.Any(m => m.Name == "ShotDelegate" && m.Parameters.Count == 1 && m.Parameters[0].Name == "shotResult"), "collision hook ABI: " + name);
        var health = game.MainModule.GetType("EFT.HealthSystem.ActiveHealthController").Methods.Single(m => m.Name == "ChangeHealth");
        Check(health.Parameters.Any(p => p.Name == "bodyPart") && health.Parameters.Any(p => p.Name == "value"), "positive healing hook parameter ABI");
        var grenade = game.MainModule.GetType("EFT.Grenade");
        Check(grenade.Methods.Single(m => m.Name == "Explosion" && m.IsStatic && m.Parameters.Count == 8).Parameters.Any(p => p.Name == "shift" && p.ParameterType.FullName == "UnityEngine.Vector3"),
            "native grenade hook exposes the explosion offset");
        var identity = rupture.MainModule.GetType("Rupture.RupturePlugin").CustomAttributes.Single(a => a.AttributeType.Name == "BepInPlugin");
        Check((string)identity.ConstructorArguments[0].Value == "com.rootdarkarchon.rupture" && (string)identity.ConstructorArguments[1].Value == "Rupture",
            "built plugin GUID and name");
        Check(!rupture.MainModule.AssemblyReferences.Any(a => a.Name.IndexOf("bundleloader", StringComparison.OrdinalIgnoreCase) >= 0 || a.Name.IndexOf("visceral", StringComparison.OrdinalIgnoreCase) >= 0), "built plugin has no legacy assembly dependency");
    }
}
