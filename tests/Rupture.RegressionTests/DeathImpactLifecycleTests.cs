using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Mono.Cecil;

internal static class DeathImpactLifecycleTests
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static void Check(bool value, string name)
    {
        if (!value) throw new Exception("FAIL: " + name);
        Console.WriteLine("PASS: " + name);
    }

    internal static void Run(Assembly assembly)
    {
        Type coordinator = assembly.GetType("Rupture.Ragdolls.Classes.RagdollCoordinator", true);
        Type impacts = assembly.GetType("Rupture.Impacts.ImpactStateService", true);
        Type victimType = impacts.GetNestedType("VictimState", Flags);
        Type targetType = assembly.GetType("Rupture.Ragdolls.Classes.CorpseInteractionTarget", true);
        Type policy = assembly.GetType("Rupture.Impacts.LimbImpactPolicy", true);
        var victims = (IDictionary)impacts.GetField("States", Flags).GetValue(null);
        object Invoke(object instance, string method, params object[] args) =>
            policy.GetMethod(method, Flags).Invoke(instance, args);

        // Sever admission against the victim's impact ledger. Detaching a registration compares Unity objects,
        // so the registration cleanup itself runs only in the game.
        const string profile = "death-impact-regression";
        object victim = Activator.CreateInstance(victimType, true);
        Array limbs = (Array)victimType.GetField("Limbs", Flags).GetValue(victim);
        object leg = limbs.GetValue(2);
        Invoke(leg, "Add", 42UL, 28.3f * 0.001f * 537.5f, 12f);
        victims.Add(profile, victim);
        try
        {
            Check(!(bool)Invoke(leg, "Add", 42UL, 15.21f, 12f), "lethal projectile cannot contribute again");
            object target = Activator.CreateInstance(targetType);
            targetType.GetField("ProfileId", Flags).SetValue(target, profile);
            var begin = impacts.GetMethod("BeginSever", Flags);
            object leftLeg = Enum.Parse(begin.GetParameters()[1].ParameterType, "LeftLeg");
            void Complete(bool succeeded) => impacts.GetMethod("Complete", Flags).Invoke(null, new[] { target, leftLeg, succeeded });
            bool Begin(float roll) => (bool)begin.Invoke(null, new[] { target, leftLeg, roll });
            Check(Begin(1f), "12ga lethal leg impact admits sever");
            Check(!Begin(0f), "duplicate lethal evaluation cannot reserve a second sever");
            Complete(false);
            Check((bool)Invoke(leg, "Add", 43UL, 15.21f, 12f) && Begin(1f), "distinct postmortem projectile can retry a rejected lethal cut");
            Complete(true);
            Check(!(bool)Invoke(leg, "Add", 44UL, 15.21f, 12f), "committed lethal sever remains final for corpse impacts");
        }
        finally { victims.Remove(profile); }

        MethodInfo replace = coordinator.GetMethod("DetachStateForDeathRegistration", Flags);
        MethodInfo detach = coordinator.GetMethod("DetachState", Flags);
        MethodInfo duplicate = coordinator.GetMethod("IsDuplicateDeathRegistration", Flags);
        using var module = AssemblyDefinition.ReadAssembly(assembly.Location);
        var registration = module.MainModule.GetType(coordinator.FullName).Methods.Single(m => m.Name == "RegisterDeath");
        var calls = registration.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().ToArray();
        Check(calls.Any(m => m.Name == replace.Name) && !calls.Any(m => m.Name == detach.Name),
            "compiled RegisterDeath uses the provisional-state replacement path");
        Check(calls.Any(m => m.Name == duplicate.Name),
            "compiled RegisterDeath uses sequence-aware duplicate detection");
        Check((bool)detach.GetParameters()[1].DefaultValue, "ordinary detach defaults to full impact cleanup");
    }
}
