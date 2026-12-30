using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class StartupAbiTests
{
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("FAIL: " + name);
        Console.WriteLine("PASS: " + name);
    }

    private static IEnumerable<TypeDefinition> Types(TypeDefinition type) =>
        new[] { type }.Concat(type.NestedTypes.SelectMany(Types));

    internal static void Run(Assembly plugin)
    {
        using var rupture = AssemblyDefinition.ReadAssembly(plugin.Location);
        var runtimeTypes = rupture.MainModule.Types.SelectMany(Types).ToArray();
        var bootstrapLease = rupture.MainModule.GetType("Rupture.Ragdolls.Classes.PhysicsBootstrapProbeLease");
        Check(bootstrapLease.Methods.Single(m => m.Name == "TrySchedule").Body.Instructions.Any(i =>
            i.Operand is MethodReference method && method.DeclaringType.Name == "UpdateController" && method.Name == "SupportRigidbody") &&
            bootstrapLease.Methods.Single(m => m.Name == "Dispose").Body.Instructions.Any(i =>
            i.Operand is MethodReference method && method.DeclaringType.Name == "UpdateController" && method.Name == "UnsupportRigidbody"),
            "production probe lease registers and retires through the EFT controller");
        var instructions = runtimeTypes.SelectMany(t => t.Methods).Where(m => m.HasBody)
            .SelectMany(m => m.Body.Instructions).ToArray();
        Check(!instructions.Any(i => i.OpCode == OpCodes.Stsfld && i.Operand is FieldReference field &&
            field.DeclaringType.FullName == "EFT.Ballistics.BallisticsCalculatorConstants" && field.Name == "HitMask"),
            "Rupture leaves the native projectile hit mask unchanged");
        Check(!instructions.Any(i => i.Operand is MethodReference method &&
            method.DeclaringType.FullName == "DeferredDecals.DeferredDecalRenderer" &&
            new[] { "Clear", "SetMaxStaticDecals", "SetMaxDynamicDecals" }.Contains(method.Name)),
            "Rupture never clears or resizes an allocated native decal renderer");

        var releasePatch = rupture.MainModule.GetType("Rupture.Ragdolls.Patches.CorpseWeaponReleasePatch");
        Check(releasePatch.Methods.Single(m => m.Name == "Prefix").CustomAttributes.Any(a => a.AttributeType.Name == "PatchPrefixAttribute"),
            "weapon binding is released before native destruction and pooling");

        var startup = rupture.MainModule.GetType("Rupture.RupturePlugin").Methods.Single(m => m.Name == "Load");
        var startupCalls = startup.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().ToArray();
        int bindConfiguration = Array.FindIndex(startupCalls, m => m.Name == "Initialize" && m.DeclaringType.FullName == "Rupture.RuptureConfiguration");
        foreach (string hooks in new[] { "DecalHooks", "ImpactHooks" })
            Check(bindConfiguration >= 0 && bindConfiguration < Array.FindIndex(startupCalls, m => m.Name == "Install" && m.DeclaringType.Name == hooks),
                "configuration is initialized before its hooks can consume it: " + hooks);
        var configType = rupture.MainModule.GetType("Rupture.RuptureConfiguration");
        Check(configType.IsAbstract && configType.IsSealed &&
            configType.Properties.All(p => p.GetMethod.IsStatic && p.PropertyType.Name.StartsWith("ConfigEntry")) &&
            !rupture.MainModule.GetType("Rupture.RupturePlugin").Properties.Any(p => p.PropertyType.Name.StartsWith("ConfigEntry")),
            "all configuration entries belong to the static configuration class");
    }
}
