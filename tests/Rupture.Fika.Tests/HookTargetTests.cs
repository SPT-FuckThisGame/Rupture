using System;
using System.Linq;
using System.Reflection;
using Fika.Core.Networking.Packets.Player.Common.SubPackets;
using HarmonyLib;
using Mono.Cecil;

/// <summary>What the adapter's hooks rely on in Fika's own code. A new Fika release that breaks one of these fails here, not in a raid.</summary>
internal static class HookTargetTests
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
    private static void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }

    internal static void Run(Assembly bridge)
    {
        Type patchBase = bridge.GetReferencedAssemblies().Select(Assembly.Load).Single(a => a.GetName().Name == "SPTushonka.Reflection")
            .GetType("SPTushonka.Reflection.Patching.ModulePatch", true);
        Type[] patches = bridge.GetTypes().Where(t => !t.IsAbstract && patchBase.IsAssignableFrom(t)).ToArray();
        Check(patches.Length == 15, "every adapter hook is a ModulePatch: " + patches.Length);
        foreach (Type patch in patches)
        {
            object instance = Activator.CreateInstance(patch, true);
            var target = (MethodBase)patch.GetMethod("GetTargetMethod", Flags).Invoke(instance, null);
            string[] names = target.GetParameters().Select(p => p.Name).ToArray();
            MethodInfo[] bodies = patch.GetMethods(Flags).Where(m => m.GetCustomAttributes().Any(a => a.GetType().Name.StartsWith("Patch", StringComparison.Ordinal))).ToArray();
            Check(target.DeclaringType != null && bodies.Length != 0 && bodies.SelectMany(m => m.GetParameters())
                    .All(p => p.Name.StartsWith("__", StringComparison.Ordinal) || names.Contains(p.Name)),
                $"{patch.Name} finds {target.DeclaringType.Name}.{target.Name} and its parameters");
        }

        // Fika's own methods are ordinary .NET code, so their hooks can be applied here; hooks on the game's native methods cannot.
        var harmony = new Harmony("rupture.fika.tests");
        int applied = 0;
        foreach (Type patch in patches)
        {
            var target = (MethodBase)patch.GetMethod("GetTargetMethod", Flags).Invoke(Activator.CreateInstance(patch, true), null);
            if (target.DeclaringType.Assembly != typeof(DamagePacket).Assembly) continue;
            HarmonyMethod Body(string attribute) => patch.GetMethods(Flags).Where(m => m.GetCustomAttributes().Any(a => a.GetType().Name == attribute))
                .Select(m => new HarmonyMethod(m)).SingleOrDefault();
            harmony.Patch(target, Body("PatchPrefixAttribute"), Body("PatchPostfixAttribute"), null, Body("PatchFinalizerAttribute"), null);
            applied++;
        }
        Check(applied == 12, "Harmony applies every hook on Fika's own methods: " + applied);
        harmony.UnpatchSelf();

        using var fika = AssemblyDefinition.ReadAssembly(typeof(DamagePacket).Assembly.Location);
        var methods = fika.MainModule.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).ToArray();
        bool Builds(MethodDefinition method) => method.Body.Instructions.Any(i => i.Operand is MethodReference m && m.Name == ".ctor" &&
            m.DeclaringType.Name == nameof(DamagePacket) && m.Parameters.Count == 7);
        bool Sends(Mono.Cecil.Cil.Instruction i) => i.Operand is GenericInstanceMethod m && m.Name == "SendPlayerPacket" && m.GenericArguments[0].Name == nameof(DamagePacket);
        MethodDefinition[] sites = methods.Where(Builds).ToArray();
        Check(new[] { "ApplyShot", "ApplyClientShot", "HandleExplosive", "HandleSniperShot" }.All(name => sites.Any(m => m.Name == name)),
            "Fika builds a damage packet for every kind of hit on another player");
        foreach (MethodDefinition site in sites)
        {
            var code = site.Body.Instructions.ToList();
            int built = code.FindIndex(i => i.Operand is MethodReference m && m.Name == ".ctor" && m.DeclaringType.Name == nameof(DamagePacket));
            int sent = code.FindIndex(built, Sends);
            Check(sent > built && sent - built <= 12 && !code.GetRange(built + 1, sent - built - 1).Any(i => i.OpCode.FlowControl == Mono.Cecil.Cil.FlowControl.Cond_Branch),
                $"{site.DeclaringType.Name}.{site.Name} sends the damage packet it has just built");
        }
        MethodDefinition execute = methods.Single(m => m.DeclaringType.Name == nameof(DamagePacket) && m.Name == "Execute");
        Check(execute.Body.Instructions.Any(i => i.Operand is MethodReference m && m.Name == "HandleDamagePacket"),
            "received damage is applied in HandleDamagePacket");
        MethodDefinition client = methods.Single(m => m.DeclaringType.Name == "FikaClientGameWorld" && m.Name == "ShotDelegate");
        Check(!client.Body.Instructions.Any(i => i.Operand is MethodReference m && m.Name == "ShotDelegate"),
            "Fika's client world does not call the game's shot handling, which the core hooks itself");
        foreach (string player in new[] { "FikaPlayer", "ObservedPlayer" })
        {
            MethodDefinition push = methods.Single(m => m.DeclaringType.Name == player && m.Name == "ApplyCorpseImpulse");
            string[] calls = push.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().Select(m => m.Name).ToArray();
            Check(calls.Contains("ApplyImpulse") && !calls.Contains("ApplyCorpseImpulse"), player + " pushes its corpse through CorpseRagdoll.ApplyImpulse only");
        }
    }
}
