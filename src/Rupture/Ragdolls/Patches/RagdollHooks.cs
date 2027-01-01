using System;
using System.Collections.Generic;
using SPTushonka.Reflection.Patching;
using Rupture.Combined.Patches;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;

namespace Rupture.Ragdolls.Patches;

/// <summary>Installs and removes every hook on EFT's corpses, impulses, headgear and grenades.</summary>
internal static class RagdollHooks
{
    private static readonly List<HookSet> Sets = new List<HookSet>();

    /// <summary>True while EFT's ragdoll lifecycle and its corpse impulse are hooked.</summary>
    internal static bool CorpseLifecycleHooked { get; private set; }

    internal static void Install()
    {
        Start("Death handling", "deaths get no corpse tracking, gore or dismemberment.", () => new ModulePatch[] { new KillPatch() });
        Start("Corpse shot impulses", "bullets do not push corpses.", () => new ModulePatch[] { new BodiesImpulsePatch() });
        LethalImpulseHooks.Install();
        RootVelocityHooks.Install();
        Start("Grenade corpse blast", "explosions do not push or dismember corpses.",
            () => new ModulePatch[] { new GrenadeDeadBodiesPatch() });
        Start("Raid start reset", "corpse state can carry over into the next raid.", () => new ModulePatch[] { new GameStartedPatch() });
        Start("Thrown headgear physics", "helmets knocked off by a lethal shot fly and settle as the game does it.",
            () => new ModulePatch[]
            {
                new HelmetThrowPhysicsPatch(), new LootRigidbodyDonePatch(), new ObservedLootRigidbodyDonePatch(), new LootStopPhysicsPatch()
            });
        Start("Headgear throw tracking", "lethal headgear removal cannot follow its inventory operations.",
            () => new ModulePatch[] { new HeadgearOperationPatch() });
        Start("Headgear of corpses with empty hands", "headgear stays on bots that die while healing.",
            () => new ModulePatch[] { new CorpseEmptyHandsPatch() });
        CorpseLifecycleHooked = Start("Corpse ragdoll lifecycle", "EFT's own corpse physics stays in charge.",
            () => new ModulePatch[]
            {
                new RagdollClassPatch(), new CorpseSleepPatch(), new ObservedCorpseSleepPatch(), new RagdollWakePatch(), new CorpseImpulsePatch()
            });
        if (!CorpseLifecycleHooked) ShadowRagdollWorld.Disable("The required native ragdoll lifecycle hooks are unavailable.");
        Start("Corpse weapon collision", "a corpse can collide with its own weapon.",
            () => new ModulePatch[] { new CorpseWeaponCollisionPatch(), new CorpseWeaponReleasePatch() });
    }

    internal static void Shutdown()
    {
        LethalImpulseHooks.Shutdown();
        RootVelocityHooks.Shutdown();
        foreach (HookSet set in Sets) set.Stop();
        Sets.Clear();
        CorpseLifecycleHooked = false;
    }

    private static bool Start(string feature, string consequence, Func<ModulePatch[]> create)
    {
        HookSet set = HookSet.TryStart(feature, consequence, create);
        if (set != null) Sets.Add(set);
        return set != null;
    }
}
