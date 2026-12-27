using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

internal static class BodyWoundTests
{
    private const BindingFlags Flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    internal static void Run(Assembly plugin)
    {
        // Every body paint, EFT's and HollywoodFX's, reaches the painter through this overload.
        MethodInfo painter = typeof(TextureDecalsPainter).GetMethod(nameof(TextureDecalsPainter.DrawDecal), new[] { typeof(List<BodyRenderer>), typeof(Vector3), typeof(Vector3) });
        MethodInfo prefix = plugin.GetType("Rupture.Dismemberment.Patches.BodyWoundPaintPatch", true).GetMethod("Take", Flags);
        ParameterInfo[] parameters = prefix.GetParameters();
        Check(painter != null && prefix.ReturnType == typeof(bool) && parameters[0].ParameterType == typeof(List<BodyRenderer>).MakeByRefType() &&
            parameters.Select(parameter => parameter.Name).SequenceEqual(new[] { "__0", "__1", "__2" }), "body paint hook matches EFT's painter");
        using var game = Mono.Cecil.AssemblyDefinition.ReadAssembly(typeof(TextureDecalsPainter).Assembly.Location);
        var callers = game.MainModule.GetType("Systems.Effects.Effects").Methods.Single(method => method.Name == "PlayerMeshesHit").Body.Instructions
            .Select(instruction => instruction.Operand).OfType<Mono.Cecil.MethodReference>().Where(method => method.Name == "DrawDecal").ToArray();
        Check(callers.Length == 1 && callers[0].Parameters.Count == 3, "EFT still paints bodies through the hooked overload");

        var replace = plugin.GetType("Rupture.Dismemberment.Patches.BodyDecalResolutionPatch", true).GetMethod("ReplacePoolSize", Flags);
        var awake = game.MainModule.GetType("TextureDecalsPainter").Methods.Single(method => method.Name == "Awake");
        Check(awake.Body.Instructions.Count(instruction => instruction.OpCode.Code == Mono.Cecil.Cil.Code.Ldc_I4 && (int)instruction.Operand == 128) == 1,
            "EFT creates its body decal pool with one constant of 128");
        CodeInstruction[] Rewrite(int count) => ((IEnumerable<CodeInstruction>)replace.Invoke(null, new object[]
            { Enumerable.Range(0, count).Select(_ => new CodeInstruction(OpCodes.Ldc_I4, 128)).Append(new CodeInstruction(OpCodes.Ret)) })).ToArray();
        CodeInstruction[] rewritten = Rewrite(1);
        Check(rewritten.Length == 2 && rewritten[0].opcode == OpCodes.Call && rewritten[0].operand is MethodInfo size && size.Name == "PoolSize" && size.ReturnType == typeof(int),
            "the pool size constant becomes a call");
        foreach (int count in new[] { 0, 2 })
        {
            bool rejected = false;
            try { Rewrite(count); }
            catch (TargetInvocationException exception) when (exception.InnerException is InvalidOperationException) { rejected = true; }
            Check(rejected, "an ambiguous pool size is rejected");
        }
        Console.WriteLine("PASS: body wound painter hook ABI, single paint entry point, and decal pool size");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Body wounds: " + message);
    }
}
