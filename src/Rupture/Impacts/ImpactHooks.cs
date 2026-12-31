using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using EFT.HealthSystem;
using Rupture.Hooks;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Rupture.Impacts;

internal static class ImpactHooks
{
    private static readonly List<HookSet> Sets = new List<HookSet>();

    internal static void Install()
    {
        Start("Impact tracking", "hits, healing, explosions and deaths are not tracked, so gore and corpse impulses lack their data.",
            () => new ModulePatch[]
            {
                new ShotPatch(), new ClientShotPatch(), new HealPatch(), new DamagePatch(), new DeathPatch(), new BlastPatch()
            });
        Start("Exit spatter replacement", "the game's own back-spatter decal is drawn as well.", () => new ModulePatch[] { new BackSpatterPatch() });
        Start("Bleeding floor stamp replacement", "the game stamps its own bleeding decals as well.",
            () => new ModulePatch[] { new BleedingStampsPatch() });
    }

    internal static void Shutdown()
    {
        foreach (HookSet set in Sets) set.Stop();
        Sets.Clear();
    }

    private static void Start(string feature, string consequence, Func<ModulePatch[]> create)
    {
        HookSet set = HookSet.TryStart(feature, consequence, create);
        if (set != null) Sets.Add(set);
    }

    internal struct ShotScope
    {
        internal bool Entered;
        internal ImpactData Impact;
        internal Rupture.Ragdolls.Classes.LethalImpulseExperiment.ShotContext Lethal;
        internal bool WoundsHandled;
    }

    internal static void EnterShot(EFT.Ballistics.Shot shot, ref ShotScope scope)
    {
        scope.Impact = ImpactStateService.Current;
        scope.Entered = true;
        ImpactStateService.Current = ImpactData.Capture(shot);
        scope.Lethal = Rupture.Ragdolls.Classes.LethalImpulseExperiment.EnterShot(shot, ImpactStateService.Current);
        ImpactStateService.CorpseImpact(shot, ImpactStateService.Current);
        ImpactStateService.RecordObservedHit(shot, ImpactStateService.Current);
        Rupture.Dismemberment.Classes.BloodStreams.PulsatingBloodStreamSystem.EmitExitSpatter(shot);
        Rupture.Dismemberment.Classes.BloodStreams.PulsatingBloodStreamSystem.EmitBackSpatter(shot);
        Rupture.Dismemberment.Classes.BloodStreams.BloodTracks.BodyHit(shot);
        scope.WoundsHandled = Rupture.Dismemberment.Classes.BloodStreams.BodyWoundSystem.BeginShot(shot);
    }

    internal static void LeaveShot(in ShotScope scope)
    {
        if (!scope.Entered) return;
        ImpactStateService.Current = scope.Impact;
        Rupture.Ragdolls.Classes.LethalImpulseExperiment.RestoreShot(scope.Lethal);
        Rupture.Dismemberment.Classes.BloodStreams.BodyWoundSystem.EndShot(scope.WoundsHandled);
    }

    private sealed class ShotPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("ImpactShotPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(GameWorld), nameof(GameWorld.ShotDelegate), typeof(EFT.Ballistics.Shot));

        [PatchPrefix]
        private static void Prefix(EFT.Ballistics.Shot shotResult, out ShotScope __state)
        {
            Probe.Hit();
            __state = default;
            try { EnterShot(shotResult, ref __state); }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchFinalizer]
        private static Exception Finalizer(Exception __exception, ShotScope __state)
        {
            try { LeaveShot(__state); }
            catch (Exception exception) { Probe.Fail(exception); }
            return __exception;
        }
    }

    private sealed class ClientShotPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("ImpactClientShotPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(ClientGameWorld), nameof(GameWorld.ShotDelegate), typeof(EFT.Ballistics.Shot));

        [PatchPrefix]
        private static void Prefix(EFT.Ballistics.Shot shotResult, out ShotScope __state)
        {
            Probe.Hit();
            __state = default;
            try { EnterShot(shotResult, ref __state); }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchFinalizer]
        private static Exception Finalizer(Exception __exception, ShotScope __state)
        {
            try { LeaveShot(__state); }
            catch (Exception exception) { Probe.Fail(exception); }
            return __exception;
        }
    }

    private sealed class HealPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("ImpactHealPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(ActiveHealthController), nameof(ActiveHealthController.ChangeHealth),
            typeof(EBodyPart), typeof(float), typeof(EFT.Ballistics.DamageInfo));

        [PatchPrefix]
        private static void Prefix(ActiveHealthController __instance, EBodyPart bodyPart, out float __state)
        {
            Probe.Hit();
            __state = float.NaN;
            try
            {
                if (Health.BotSeverStateService.Leg(bodyPart) >= 0) __state = __instance.GetBodyPartHealth(bodyPart, false).Current;
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchPostfix]
        private static void Postfix(ActiveHealthController __instance, EBodyPart bodyPart, float value, float __state)
        {
            try { ImpactStateService.Healed(__instance, bodyPart, value, __state); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    private sealed class DamagePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("ImpactDamagePatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(ActiveHealthController), nameof(ActiveHealthController.ApplyDamage),
            typeof(EBodyPart), typeof(float), typeof(EFT.Ballistics.DamageInfo));

        [PatchPrefix]
        private static void Prefix(ActiveHealthController __instance, EBodyPart bodyPart, out float __state)
        {
            Probe.Hit();
            __state = float.NaN;
            try
            {
                if (Health.BotSeverStateService.Leg(bodyPart) >= 0) __state = __instance.GetBodyPartHealth(bodyPart, false).Current;
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchPostfix]
        private static void Postfix(ActiveHealthController __instance, EBodyPart bodyPart, EFT.Ballistics.DamageInfo damageInfo,
            float __result, float __state)
        {
            try
            {
                Player player = __instance.Player;
                ImpactStateService.RecordDamage(player, damageInfo, bodyPart, __result, __state);
                Health.BotSeverStateService.ExplosionDamaged(player, damageInfo, bodyPart, __result);
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    private sealed class DeathPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("ImpactDeathPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(Player), nameof(Player.OnDead), typeof(EDamageType));

        [PatchPrefix]
        private static void Prefix(Player __instance, EDamageType damageType)
        {
            Probe.Hit();
            try
            {
                if (damageType == EDamageType.Bullet)
                    Rupture.Ragdolls.Classes.LethalImpulseExperiment.Death(__instance, __instance.LastDamageInfo, ImpactStateService.Current);
                Health.BotSeverStateService.Death(__instance);
                Rupture.Dismemberment.Classes.BloodStreams.BloodTracks.TrackCorpse(__instance, damageType);
                ImpactStateService.QueueDeath(__instance, damageType);
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    private sealed class BlastPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("ImpactBlastPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(ExplosionSharedMethods), nameof(ExplosionSharedMethods.Explosion),
            typeof(IExplosiveItem), typeof(Vector3), typeof(int), typeof(EFT.Ballistics.IBallisticsCalculator), typeof(EFT.InventoryLogic.Item),
            typeof(Il2CppSystem.Func<EFT.Ballistics.DamageInfo>), typeof(float), typeof(float), typeof(Il2CppSystem.Nullable<Vector3>), typeof(bool));

        [PatchPrefix]
        private static void Prefix(IExplosiveItem grenadeItem, Vector3 explosionPosition, EFT.InventoryLogic.Item originalWeaponItem,
            out ExplosionEventScope __state)
        {
            Probe.Hit();
            __state = default;
            try
            {
                bool real = grenadeItem != null && !grenadeItem.IsDummy;
                __state = ExplosionEventScope.EnterBlast(explosionPosition, real ? grenadeItem.MaxExplosionDistance : 0f);
                LivingExplosionEvents.Register(originalWeaponItem?.Id);
                if (real && grenadeItem.GetStrength > 0f)
                    Rupture.Dismemberment.Classes.BloodStreams.BloodTracks.Blast(explosionPosition, grenadeItem.MaxExplosionDistance);
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchFinalizer]
        private static Exception Finalizer(Exception __exception, ExplosionEventScope __state)
        {
            try { ExplosionEventScope.Restore(__state); }
            catch (Exception exception) { Probe.Fail(exception); }
            return __exception;
        }
    }

    /// <summary>
    /// Deliberate skipping prefix: replaces EFT's ungated single back-spatter decal (it fires for almost every
    /// non-deflected body hit) with Rupture's exit spatter, only while that feature is active. Vanilla runs unchanged
    /// whenever the feature is off, headless or faulted.
    /// </summary>
    private sealed class BackSpatterPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("ImpactBackSpatterPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(Il2CppSystems.Effects.EffectsCommutator),
            nameof(Il2CppSystems.Effects.EffectsCommutator.CheckEnvironmentHitAfterBodyHit), typeof(EFT.Ballistics.Shot));

        [PatchPrefix]
        private static bool Prefix()
        {
            Probe.Hit();
            try { return !Rupture.Dismemberment.Classes.BloodStreams.PulsatingBloodStreamSystem.ExitSpatterActive(); }
            catch (Exception exception) { Probe.Fail(exception); return true; }
        }
    }

    /// <summary>
    /// Deliberate skipping prefix: EFT stamps one bleeding decal straight under every heavily bleeding player on a
    /// 1-3 s timer (KB effects/heavy-bleeding-floor-decals.md). While procedural blood paints Rupture's own drops, skip it.
    /// </summary>
    private sealed class BleedingStampsPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("ImpactBleedingStampsPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(Il2CppSystems.Effects.EffectsCommutator),
            nameof(Il2CppSystems.Effects.EffectsCommutator.UpdatePlayersBleedings));

        [PatchPrefix]
        private static bool Prefix(Il2CppSystems.Effects.EffectsCommutator __instance)
        {
            Probe.Hit();
            try { return Rupture.Dismemberment.Classes.BloodStreams.BloodTracks.ReplaceStockBleeding(__instance._playerBleedingDecalTimes); }
            catch (Exception exception) { Probe.Fail(exception); return true; }
        }
    }
}
