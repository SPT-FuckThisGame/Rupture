using System;
using System.Linq;
using System.Reflection;
using Mono.Cecil;

internal static class ClothingLoaderAbiTests
{
    private static void Check(bool value, string message) { if (!value) throw new Exception("FAIL: " + message); Console.WriteLine("PASS: " + message); }
    internal static void Run(Assembly rupture)
    {
        using var binary = AssemblyDefinition.ReadAssembly(rupture.Location);
        var loader = binary.MainModule.GetType("Rupture.Clothing.ClothingBundleLoader");
        Check(loader != null, "clothing loader is present");

        // The one target looked up by shape rather than by name.
        var bundle = loader.Methods.Single(m => m.Name == "Register").Parameters[0].ParameterType;
        using var owner = Binaries.ReadInterop(bundle.Scope.Name);
        Check(owner.MainModule.GetType(bundle.FullName).Methods.Count(m => m.IsConstructor && !m.IsStatic && m.Parameters.Count == 5) == 1,
            "installed bundle type has exactly the hooked constructor");

        Check(!loader.Fields.Any(f => f.Name == "_plan"), "runtime no longer creates a global clothing discovery task");
        Check(loader.Methods.Single(m => m.Name == "BeforeLoad").Body.Instructions.Any(i =>
            i.Operand is MethodReference m && m.Name == "set__bundleCheck"), "clothing preparation uses native awaited validation callback");
        Check(binary.MainModule.GetType("Rupture.Dismemberment.Classes.Limbs.UnreadableLimbMeshes") == null, "mesh blacklist removed");
        var clothing = binary.MainModule.Types.Where(t => t.Namespace == "Rupture.Clothing").SelectMany(t => new[] { t }.Concat(t.NestedTypes));
        Check(!clothing.SelectMany(t => t.Methods).Where(m => m.HasBody).SelectMany(m => m.Body.Instructions).Any(i =>
            i.Operand is MethodReference m && m.DeclaringType.FullName == "System.IO.File" &&
            (m.Name.StartsWith("Write") || m.Name == "Create" || m.Name == "Delete")), "runtime clothing recovery does not write bundle files");
    }
}
