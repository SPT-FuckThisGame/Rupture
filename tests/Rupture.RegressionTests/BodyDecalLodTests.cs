using System;
using System.Linq;
using System.Reflection;
using Mono.Cecil;

internal static class BodyDecalLodTests
{
    internal static void Run(Assembly assembly)
    {
        using var plugin = AssemblyDefinition.ReadAssembly(assembly.Location);
        var calls = plugin.MainModule.GetType("Rupture.Dismemberment.Patches.BodyDecalDrawPatch").Methods.Single(m => m.Name == "Prefix")
            .Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().Select(m => m.Name).ToArray();
        int guard = Array.IndexOf(calls, "IsAlive");
        // The prefix stands in for EFT's method, so it must reject a destroyed renderer before touching it.
        if (guard < 0 || guard > Array.IndexOf(calls, "get_isVisible") || guard > Array.IndexOf(calls, "DrawRenderer"))
            throw new Exception("Native decal consumption is missing the renderer lifetime guard.");
        Console.WriteLine("PASS: body decal replacement rejects destroyed renderers before drawing");
    }
}
