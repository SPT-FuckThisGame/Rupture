using System;
using System.Linq;
using System.Reflection;
using Mono.Cecil;

internal static class HeadgearDiagnosticsTests
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static void Check(bool ok, string message)
    { if (!ok) throw new Exception(message); Console.WriteLine("PASS: " + message); }
    internal static void Run(Assembly core)
    {
        var type = core.GetType("Rupture.Ragdolls.Classes.HeadgearAuditTrail", true);
        object trail = Activator.CreateInstance(type, true);
        object Call(string method, params object[] args) => type.GetMethod(method, Flags).Invoke(trail, args);
        for (int i = 0; i < 12; i++) Call("Add", "mask", "event-" + i);
        string report = (string)Call("Report", "mask");
        Check(!report.Contains("event-3") && report.Contains("event-4") && report.Contains("event-11"), "headgear audit retains the last eight events");
        Check(Call("Report", "mask") == null, "repeated pickup failures produce one bounded report per retained item");
        string evicted = null;
        for (int i = 0; i < 256; i++) evicted = (string)Call("Add", "item-" + i, new string('x', 2048));
        Check(evicted == "mask" && (int)type.GetProperty("Count", Flags).GetValue(trail) == 256 && !(bool)Call("Contains", "mask"),
            "headgear history bounds item count and reports eviction to the evidence cache");
        Check(((string)Call("Report", "item-255")).Length == 512, "headgear audit bounds external exception text");
        Call("Clear"); Call("Add", "mask", "new raid");
        Check((string)Call("Report", "mask") == "new raid", "raid reset clears failure suppression and old history");

        var evidenceType = core.GetType("Rupture.Ragdolls.Classes.HeadgearThrowEvidence", true);
        var evidence = Activator.CreateInstance(evidenceType, true);
        for (int mask = 0; mask < 8; mask++)
        {
            evidenceType.GetField("Finished", Flags).SetValue(evidence, (mask & 1) != 0);
            evidenceType.GetField("Successful", Flags).SetValue(evidence, (mask & 2) != 0);
            evidenceType.GetField("WorldCreated", Flags).SetValue(evidence, (mask & 4) != 0);
            Check((bool)evidenceType.GetProperty("Complete", Flags).GetValue(evidence) == (mask == 7),
                "throw completion requires successful terminal result and world loot: " + mask);
        }
        evidenceType.GetField("Successful", Flags).SetValue(evidence, false);
        Check(evidenceType.GetProperty("Failure", Flags).GetValue(evidence) != null, "failed operation is not mistaken for completed removal");

        // The operation hook injects this argument by name, and the thrown-loot hooks settle through these.
        using var module = AssemblyDefinition.ReadAssembly(core.Location);
        using var game = Binaries.ReadGame();
        var execute = game.MainModule.GetType("EFT.InventoryLogic.Operations.AbstractOperation").Methods
            .Single(m => m.Name == "Execute" && m.Parameters.Count == 1);
        Check(execute.Parameters[0].Name == "callback", "installed operation callback observer signature");
        var patch = module.MainModule.GetType("Rupture.Ragdolls.Patches.HeadgearOperationPatch");
        Check(patch.Methods.Single(m => m.Name == "Finalizer").ReturnType.FullName == "System.Void", "operation diagnostic finalizer does not replace game exceptions");
        var thrownCalls = module.MainModule.GetType("Rupture.Ragdolls.Patches.HelmetThrowPhysicsPatch").Methods.Single(m => m.Name == "Postfix")
            .Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().ToArray();
        Check(thrownCalls.Any(m => m.Name == "ConsumeReplicatedThrow") && thrownCalls.Any(m => m.Name == "Track") &&
            !thrownCalls.Any(m => m.Name == "SupportRigidbody"),
            "authority and replicated throws enter cleanup without adding standalone support registrations");
    }
}
