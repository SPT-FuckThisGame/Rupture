using System;
using System.Linq;
using System.Reflection;
using EFT;
using EFT.Ballistics;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Rupture.Impacts;
using UnityEngine;

internal static class NaturalDeathTests
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }
    internal static void Run(Assembly assembly)
    {
        var sample = new ImpactData { Projectile = 12UL, MassGrams = 10f, Speed = 800f, HasMasterOrigin = true, MasterOrigin = new Vector3(50, 10, 50) };
        ImpactData Prepare(DamageInfo damage, bool scoped = false, Vector3 origin = default) =>
            DeathImpactPolicy.PrepareSample(damage, sample, scoped, origin);
        var mine = new DamageInfo { DamageType = EDamageType.Landmine, Damage = 100 };
        ImpactData unknown = Prepare(mine);
        Check(!unknown.HasMasterOrigin && !DeathImpactPolicy.HasSpatialExplosion(mine, unknown), "synthetic minefield death cannot borrow stale projectile origin or imply a world-zero blast");
        ImpactData worldZero = Prepare(mine, true);
        Check(worldZero.HasMasterOrigin && DeathImpactPolicy.HasSpatialExplosion(mine, worldZero) && worldZero.Projectile == 0,
            "explicit world-zero explosion retains spatial effects without projectile momentum");
        mine.MasterOrigin = new Vector3(2, 3, 4);
        ImpactData native = Prepare(mine, true, new Vector3(9, 9, 9));
        Check(native.MasterOrigin == mine.MasterOrigin && DeathImpactPolicy.HasSpatialExplosion(mine, native), "native radial center takes precedence over unrelated samples and scopes");
        mine.MasterOrigin = new Vector3(float.NaN, 0, 0);
        Check(!DeathImpactPolicy.HasSpatialExplosion(mine, Prepare(mine)), "nonfinite blast origins cannot drive spatial effects");
        mine.Damage = 0; mine.MasterOrigin = Vector3.zero;
        Check(!Prepare(mine, true).HasMasterOrigin && !DeathImpactPolicy.HasSpatialExplosion(mine, worldZero), "environmental lifecycle-only fallback cannot synthesize explosion damage");
        var fragment = new DamageInfo { DamageType = EDamageType.GrenadeFragment, Damage = 100 };
        ImpactData restored = Prepare(fragment);
        Check(restored.MasterOrigin == sample.MasterOrigin && restored.Projectile == 0,
            "fragment envelope preserves its launch origin without adopting bullet gore eligibility");
        ImpactData bullet = Prepare(new DamageInfo { DamageType = EDamageType.Bullet, Damage = 100 });
        Check(bullet.Projectile == 12UL && bullet.Speed == 800f, "ordinary lethal bullet retains its captured momentum");

        Type impacts = assembly.GetType("Rupture.Impacts.ImpactStateService", true);
        Type coordinator = assembly.GetType("Rupture.Ragdolls.Classes.RagdollCoordinator", true);
        using var module = AssemblyDefinition.ReadAssembly(assembly.Location);
        MethodDefinition Method(Type type, string name) => module.MainModule.GetType(type.FullName).Methods.Single(m => m.Name == name);
        var update = Method(impacts, "Update").Body.Instructions;
        Check(update.Select(i => i.Operand).OfType<MethodReference>().First().Name == "ProcessPendingDeaths", "death fallback runs before the once-per-second prune gate");
        var pendingInstructions = Method(impacts, "ProcessPendingDeaths").Body.Instructions;
        var pending = pendingInstructions.Select(i => i.Operand).OfType<MethodReference>().ToArray();
        Check(pending.Any(m => m.Name == "ConsumeQueuedDeath") && pending.Any(m => m.Name == "get_IsAlive") && pending.Any(m => m.Name == "TryGetValue") &&
            pendingInstructions.Any(i => i.OpCode == OpCodes.Bne_Un || i.OpCode == OpCodes.Bne_Un_S),
            "fallback checks revival and compares the queued lifetime against the current victim registry");
        var settle = Method(coordinator, "SendSettle").Body.Instructions.ToArray();
        int send = Array.FindIndex(settle, i => i.Operand is MethodReference m && m.Name == "Send");
        int sent = Array.FindIndex(settle, i => i.OpCode == OpCodes.Stfld && i.Operand is FieldReference f && f.Name == "SettleSent");
        Check(send >= 0 && sent > send, "settle completion is committed after the transport call");
        using var game = Binaries.ReadGame();
        Check(game.MainModule.GetType("EFT.Player").Methods.Single(m => m.Name == "OnDead").Parameters.Single().Name == "damageType",
            "common Player.OnDead hook matches the installed EFT ABI");
    }
}
