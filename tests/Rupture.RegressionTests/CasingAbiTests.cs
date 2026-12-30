using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class CasingAbiTests
{
    internal static void Run(Assembly plugin)
    {
        void Check(bool value, string name) { if (!value) throw new Exception(name); Console.WriteLine("PASS: " + name); }
        using var binary = AssemblyDefinition.ReadAssembly(plugin.Location);
        var load = binary.MainModule.GetType("Rupture.RupturePlugin").Methods.Single(m => m.Name == "Load");
        var install = load.Body.Instructions.Single(i => i.Operand is MethodReference m && m.DeclaringType.FullName == "Rupture.Casings.CasingHooks" && m.Name == "Install");
        int index = load.Body.Instructions.IndexOf(install);
        var guard = load.Body.Instructions[index - 1];
        Check((guard.OpCode.Code == Code.Brfalse || guard.OpCode.Code == Code.Brfalse_S) && guard.Operand is Instruction skip &&
            load.Body.Instructions.IndexOf(skip) > index &&
            load.Body.Instructions.Take(index).Any(i => i.Operand is MethodReference role && role.Name == "get_IsHeadless"),
            "compiled headless branch skips casing registration before any service construction");
        var casingHooks = binary.MainModule.GetType("Rupture.Casings.CasingHooks");
        Check(!casingHooks.Methods.Any(m => m.Name == ".cctor"), "casing hook type has no eager service allocation");
        var config = plugin.GetType("Rupture.RuptureConfiguration");
        object entry = config.GetProperty("MaximumCasings", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).GetValue(null);
        Check((int)entry.GetType().GetProperty("Value").GetValue(entry) == 4096, "local casing capacity defaults to 4096");
        var fields = new[] { ("CasingDescriptor", 112), ("CasingImpact", 56), ("CasingState", 56), ("CasingContact", 40) };
        foreach (var (name, expected) in fields)
        {
            Type type = plugin.GetType("Rupture.Ragdolls.External." + name, true);
            Check(Marshal.SizeOf(type) == expected, "casing native layout size: " + name);
            Check(type.GetFields().All(f => !f.FieldType.IsClass), "casing wire data contains no managed or Unity object: " + name);
        }
    }
}
