using System;
using System.Reflection;
using EFT;
using EFT.HealthSystem;
using HarmonyLib;
using UnityEngine;

namespace Rupture.Impacts;

internal static class ImpactHooks
{
    private static readonly Harmony Patches = new Harmony("com.rootdarkarchon.rupture.impacts");
    internal static void Install()
    {
        foreach (Type type in new[] { typeof(GameWorld), typeof(ClientGameWorld) })
        {
            MethodInfo method = type.GetMethod(nameof(GameWorld.ShotDelegate), BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                null, new[] { typeof(EFT.Ballistics.Shot) }, null);
            if (method == null) throw new MissingMethodException(type.FullName, nameof(GameWorld.ShotDelegate));
            Patches.Patch(method, prefix: Method(nameof(ShotPrefix)), finalizer: Method(nameof(ShotFinally)));
        }
        var healthArgs = new[] { typeof(EBodyPart), typeof(float), typeof(EFT.Ballistics.DamageInfo) };
        Patches.Patch(AccessTools.Method(typeof(ActiveHealthController), nameof(ActiveHealthController.ChangeHealth), healthArgs),
            prefix: Method(nameof(HealPrefix)), postfix: Method(nameof(HealPostfix)));
        Patches.Patch(AccessTools.Method(typeof(ActiveHealthController), nameof(ActiveHealthController.ApplyDamage), healthArgs),
            prefix: Method(nameof(DamagePrefix)), postfix: Method(nameof(DamagePostfix)));
        Patches.Patch(AccessTools.Method(typeof(Player), nameof(Player.OnDead), new[] { typeof(EDamageType) }), prefix: Method(nameof(DeathPrefix)));
        Patches.Patch(AccessTools.Method(typeof(ExplosionSharedMethods), nameof(ExplosionSharedMethods.Explosion)),
            prefix: Method(nameof(BlastPrefix)), finalizer: Method(nameof(BlastFinally)));
        // Deliberate skipping prefix: replaces EFT's ungated single back-spatter decal (it fires for almost every
        // non-deflected body hit) with Rupture's exit spatter, only while that feature is active.
        MethodInfo backSpatter = typeof(Systems.Effects.EffectsCommutator).GetMethod(nameof(Systems.Effects.EffectsCommutator.CheckEnvironmentHitAfterBodyHit),
            BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly, null, new[] { typeof(EFT.Ballistics.Shot) }, null);
        if (backSpatter == null) throw new MissingMethodException(typeof(Systems.Effects.EffectsCommutator).FullName, nameof(Systems.Effects.EffectsCommutator.CheckEnvironmentHitAfterBodyHit));
        Patches.Patch(backSpatter, prefix: Method(nameof(BackSpatterPrefix)));
        // Deliberate skipping prefix: EFT stamps one bleeding decal straight under every heavily bleeding player on a
        // 1-3 s timer (KB effects/heavy-bleeding-floor-decals.md). While procedural blood paints Rupture's own drops, skip it.
        MethodInfo bleedingStamps = typeof(Systems.Effects.EffectsCommutator).GetMethod(nameof(Systems.Effects.EffectsCommutator.UpdatePlayersBleedings),
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
        if (bleedingStamps == null) throw new MissingMethodException(typeof(Systems.Effects.EffectsCommutator).FullName, nameof(Systems.Effects.EffectsCommutator.UpdatePlayersBleedings));
        Patches.Patch(bleedingStamps, prefix: Method(nameof(BleedingStampsPrefix)));
    }
    internal static void Shutdown() => Patches.UnpatchSelf();
    private static HarmonyMethod Method(string name) => new HarmonyMethod(typeof(ImpactHooks), name);
    internal struct ShotScope
    {
        internal ImpactData Impact;
        internal Rupture.Ragdolls.Classes.LethalImpulseExperiment.ShotContext Lethal;
        internal bool WoundsHandled;
    }
    internal static void ShotPrefix(EFT.Ballistics.Shot shotResult, out ShotScope __state)
    {
        __state = new ShotScope { Impact = ImpactStateService.Current };
        ImpactStateService.Current = ImpactData.Capture(shotResult);
        __state.Lethal = Rupture.Ragdolls.Classes.LethalImpulseExperiment.EnterShot(shotResult, ImpactStateService.Current);
        ImpactStateService.CorpseImpact(shotResult, ImpactStateService.Current);
        ImpactStateService.RecordObservedHit(shotResult, ImpactStateService.Current);
        Rupture.Dismemberment.Classes.BloodStreams.PulsatingBloodStreamSystem.EmitExitSpatter(shotResult);
        Rupture.Dismemberment.Classes.BloodStreams.PulsatingBloodStreamSystem.EmitBackSpatter(shotResult);
        Rupture.Dismemberment.Classes.BloodStreams.BloodTracks.BodyHit(shotResult);
        __state.WoundsHandled = Rupture.Dismemberment.Classes.BloodStreams.BodyWoundSystem.BeginShot(shotResult);
    }
    /// <summary>
    /// Skipping prefix. ExitSpatterActive is false whenever the feature is off, headless or faulted, so vanilla then runs unchanged.
    /// </summary>
    private static bool BackSpatterPrefix() => !Rupture.Dismemberment.Classes.BloodStreams.PulsatingBloodStreamSystem.ExitSpatterActive();
    /// <summary>Skipping prefix. Vanilla runs unchanged whenever procedural environment blood is not drawing.</summary>
    private static bool BleedingStampsPrefix(System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<IPlayer, float>> ____playerBleedingDecalTimes) =>
        Rupture.Dismemberment.Classes.BloodStreams.BloodTracks.ReplaceStockBleeding(____playerBleedingDecalTimes);
    internal static Exception ShotFinally(Exception __exception, ShotScope __state)
    {
        ImpactStateService.Current = __state.Impact;
        Rupture.Ragdolls.Classes.LethalImpulseExperiment.RestoreShot(__state.Lethal);
        Rupture.Dismemberment.Classes.BloodStreams.BodyWoundSystem.EndShot(__state.WoundsHandled);
        return __exception;
    }
    private static void DamagePrefix(ActiveHealthController __instance, EBodyPart bodyPart, out float __state) =>
        __state = Health.BotSeverStateService.Leg(bodyPart) >= 0 ? __instance.GetBodyPartHealth(bodyPart, false).Current : float.NaN;
    private static void DamagePostfix(ActiveHealthController __instance, EBodyPart bodyPart, EFT.Ballistics.DamageInfo damageInfo, float __result, float __state)
    {
        ImpactStateService.RecordDamage(__instance.Player, damageInfo, bodyPart, __result, __state);
        Health.BotSeverStateService.ExplosionDamaged(__instance.Player, damageInfo, bodyPart, __result);
    }
    private static void BlastPrefix(IExplosiveItem grenadeItem, Vector3 explosionPosition, EFT.InventoryLogic.Item originalWeaponItem,
        out ExplosionEventScope __state)
    {
        __state = ExplosionEventScope.EnterBlast(explosionPosition, grenadeItem?.IsDummy == false ? grenadeItem.MaxExplosionDistance : 0f);
        LivingExplosionEvents.Register(originalWeaponItem?.Id);
        if (grenadeItem?.IsDummy == false && grenadeItem.GetStrength > 0f)
            Rupture.Dismemberment.Classes.BloodStreams.BloodTracks.Blast(explosionPosition, grenadeItem.MaxExplosionDistance);
    }
    private static Exception BlastFinally(Exception __exception, ExplosionEventScope __state)
    { ExplosionEventScope.Restore(__state); return __exception; }
    private static void HealPrefix(ActiveHealthController __instance, EBodyPart bodyPart, out float __state) =>
        __state = Health.BotSeverStateService.Leg(bodyPart) >= 0 ? __instance.GetBodyPartHealth(bodyPart, false).Current : float.NaN;
    private static void HealPostfix(ActiveHealthController __instance, EBodyPart bodyPart, float value, float __state) =>
        ImpactStateService.Healed(__instance, bodyPart, value, __state);
    private static void DeathPrefix(Player __instance, EDamageType damageType, EFT.Ballistics.DamageInfo ___LastDamageInfo)
    {
        if (damageType == EDamageType.Bullet)
            Rupture.Ragdolls.Classes.LethalImpulseExperiment.Death(__instance, ___LastDamageInfo, ImpactStateService.Current);
        Health.BotSeverStateService.Death(__instance);
        Rupture.Dismemberment.Classes.BloodStreams.BloodTracks.TrackCorpse(__instance, damageType);
        ImpactStateService.QueueDeath(__instance, damageType);
    }
}
