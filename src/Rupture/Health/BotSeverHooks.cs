using System;
using System.Reflection;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using HarmonyLib;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;
using SPTushonka.Reflection.Patching;

namespace Rupture.Health;

internal static class BotSeverHooks
{
    private static HookSet _hooks;
    [ThreadStatic] private static ActiveHealthController.MedEffect _surgery;
    private struct MedCompletionState
    {
        internal bool Entered;
        internal ActiveHealthController.MedEffect Previous;
        internal ActiveHealthController.Effect Heavy, Light, Fracture;
    }

    /// <summary>A severed leg must restrict its bot, so severing stays off without these hooks.</summary>
    internal static bool Installed => _hooks != null;

    internal static void Install() => _hooks = HookSet.TryStart("Living bot leg severing", "legs of living bots are not severed.",
        () => new ModulePatch[]
        {
            new RestorePatch(), new FullRestorePatch(), new FracturePatch(), new BleedAddPatch(), new SurgeryPatch(),
            new PronePatch(), new PosePatch(), new VaultPatch(), new CanJumpPatch(), new CanPronePatch(),
            new SprintPatch(), new TriggerPatch(), new SurgicalTargetPatch()
        });

    internal static void Shutdown()
    {
        _hooks?.Stop();
        _hooks = null;
        _surgery = null;
    }

    private static void CaptureLegTreatment(ActiveHealthController.MedEffect effect, ref MedCompletionState state)
    {
        if (BotSeverStateService.Leg(effect.BodyPart) < 0 || effect._healthEffects == null) return;
        var heavy = effect.HealthController.FindActiveEffect<ActiveHealthController.HeavyBleeding>(effect.BodyPart);
        var light = effect.HealthController.FindActiveEffect<ActiveHealthController.LightBleeding>(effect.BodyPart);
        var fracture = effect.HealthController.FindActiveEffect<ActiveHealthController.Fracture>(effect.BodyPart);
        if (CanTreat(effect, EDamageEffectType.HeavyBleeding, heavy != null)) state.Heavy = heavy;
        if (CanTreat(effect, EDamageEffectType.LightBleeding, light != null)) state.Light = light;
        if (CanTreat(effect, EDamageEffectType.Fracture, fracture != null)) state.Fracture = fracture;
    }

    private static bool CanTreat(ActiveHealthController.MedEffect effect, EDamageEffectType type, bool present) => present &&
        effect._healthEffects.DamageEffects.TryGetValue(type, out var treatment) &&
        (effect._medKit == null || effect._medKit.HpResource >= treatment.Cost);

    private static bool WasTreated(ActiveHealthController.Effect effect) => effect != null && !effect.Existing;

    private sealed class SurgeryPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("BotSeverSurgeryPatch");

        protected override MethodBase GetTargetMethod() =>
            Target(typeof(ActiveHealthController.MedEffect), nameof(ActiveHealthController.MedEffect.Residue));

        [PatchPrefix]
        private static void Prefix(ActiveHealthController.MedEffect __instance, out MedCompletionState __state)
        {
            Probe.Hit();
            __state = new MedCompletionState { Previous = _surgery, Entered = true };
            try
            {
                if (!__instance._interrupted) CaptureLegTreatment(__instance, ref __state);
                _surgery = !__instance._interrupted && __instance._healthEffects?.AffectsAny(EDamageEffectType.DestroyedPart) == true
                    ? __instance : null;
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchPostfix]
        private static void Postfix(ActiveHealthController.MedEffect __instance, MedCompletionState __state)
        {
            try
            {
                if (!__instance._interrupted && (WasTreated(__state.Heavy) || WasTreated(__state.Light) || WasTreated(__state.Fracture)))
                    Impacts.ImpactStateService.Restored(__instance.HealthController, __instance.BodyPart);
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchFinalizer]
        private static Exception Finalizer(Exception __exception, MedCompletionState __state)
        {
            if (__state.Entered) _surgery = __state.Previous;
            return __exception;
        }
    }

    private sealed class RestorePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("BotSeverRestorePatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(ActiveHealthController),
            nameof(ActiveHealthController.RestoreBodyPart), typeof(EBodyPart), typeof(float));

        [PatchPrefix]
        private static bool Prefix(ActiveHealthController __instance, EBodyPart bodyPart, ref bool __result)
        {
            Probe.Hit();
            try
            {
                if (!BotSeverStateService.Severed(__instance.Player, bodyPart)) return true;
                if (!BotSeverStateService.Untreated(__instance.Player, bodyPart)) { __result = false; return false; }
                if (_surgery == null || _surgery.HealthController?.Pointer != __instance.Pointer || _surgery.BodyPart != bodyPart || _surgery._interrupted)
                { __result = false; return false; }
                // Let the native completion charge the item and publish the normal restored event.
                // Its skill-adjusted calculation cannot exceed one when the input maximum is one.
                __instance.BodyState[bodyPart].Health = new HealthValue(0f, 1f);
            }
            catch (Exception exception) { Probe.Fail(exception); }
            return true;
        }

        [PatchPostfix]
        private static void Postfix(ActiveHealthController __instance, EBodyPart bodyPart, bool __result)
        {
            if (!__result) return;
            try
            {
                Impacts.ImpactStateService.Restored(__instance, bodyPart);
                if (_surgery != null && BotSeverStateService.Untreated(__instance.Player, bodyPart))
                    BotSeverStateService.Treated(__instance, bodyPart);
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    private sealed class FullRestorePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("BotSeverFullRestorePatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(ActiveHealthController),
            nameof(ActiveHealthController.FullRestoreBodyPart), typeof(EBodyPart));

        [PatchPrefix]
        private static bool Prefix(ActiveHealthController __instance, EBodyPart bodyPart, ref bool __result)
        {
            Probe.Hit();
            try
            {
                if (!BotSeverStateService.Severed(__instance.Player, bodyPart)) return true;
                if (BotSeverStateService.Untreated(__instance.Player, bodyPart)) { __result = false; return false; }
                BotSeverStateService.ClampTreated(__instance, bodyPart);
            }
            catch (Exception exception) { Probe.Fail(exception); }
            return true;
        }

        [PatchPostfix]
        private static void Postfix(ActiveHealthController __instance, EBodyPart bodyPart, bool __result)
        {
            if (!__result) return;
            try { Impacts.ImpactStateService.Restored(__instance, bodyPart); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    private sealed class FracturePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("BotSeverFracturePatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(ActiveHealthController),
            nameof(ActiveHealthController.DoFracture), typeof(EBodyPart));

        [PatchPrefix]
        private static bool Prefix(ActiveHealthController __instance, EBodyPart bodyPart)
        {
            Probe.Hit();
            try { return !BotSeverStateService.Severed(__instance.Player, bodyPart); }
            catch (Exception exception) { Probe.Fail(exception); return true; }
        }
    }

    /// <summary>Blocks a new bleeding effect on a severed leg at its first state transition (None to Added), before it is registered or synced.</summary>
    private sealed class BleedAddPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("BotSeverBleedAddPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(ActiveHealthController.Effect),
            nameof(ActiveHealthController.Effect.NextState));

        [PatchPrefix]
        private static bool Prefix(ActiveHealthController.Effect __instance)
        {
            Probe.Hit();
            try
            {
                return __instance.State != EEffectState.None || __instance is not ActiveHealthController.Bleeding ||
                    __instance.HealthController == null ||
                    !BotSeverStateService.Severed(__instance.HealthController.Player, __instance.BodyPart);
            }
            catch (Exception exception) { Probe.Fail(exception); return true; }
        }
    }

    private sealed class PronePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("BotSeverPronePatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(MovementContext), "set_IsInPronePose", typeof(bool));

        [PatchPrefix]
        private static bool Prefix(MovementContext __instance, bool value)
        {
            Probe.Hit();
            try { return value || !BotSeverStateService.Restricted(__instance._player); }
            catch (Exception exception) { Probe.Fail(exception); return true; }
        }
    }

    private sealed class PosePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("BotSeverPosePatch");

        protected override MethodBase GetTargetMethod() =>
            Target(typeof(MovementContext), nameof(MovementContext.SetPoseLevel), typeof(float), typeof(bool));

        [PatchPrefix]
        private static bool Prefix(MovementContext __instance, float poseLevel)
        {
            Probe.Hit();
            try { return poseLevel <= 0f || !BotSeverStateService.Restricted(__instance._player); }
            catch (Exception exception) { Probe.Fail(exception); return true; }
        }
    }

    private sealed class VaultPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("BotSeverVaultPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(MovementContext), nameof(MovementContext.TryVaulting));

        [PatchPrefix]
        private static bool Prefix(MovementContext __instance, ref bool __result)
        {
            Probe.Hit();
            try
            {
                if (!BotSeverStateService.Restricted(__instance._player)) return true;
                __result = false;
                return false;
            }
            catch (Exception exception) { Probe.Fail(exception); return true; }
        }
    }

    private sealed class CanJumpPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("BotSeverCanJumpPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(MovementContext), "get_CanJump");

        [PatchPostfix]
        private static void Postfix(MovementContext __instance, ref bool __result)
        {
            Probe.Hit();
            try { if (BotSeverStateService.Restricted(__instance._player)) __result = false; }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    private sealed class CanPronePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("BotSeverCanPronePatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(MovementContext), "get_CanProne");

        [PatchPostfix]
        private static void Postfix(MovementContext __instance, ref bool __result)
        {
            Probe.Hit();
            try { if (BotSeverStateService.Restricted(__instance._player)) __result = true; }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    private sealed class SprintPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("BotSeverSprintPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(Player), nameof(Player.EnableSprint), typeof(bool));

        [PatchPrefix]
        private static bool Prefix(Player __instance, bool enable)
        {
            Probe.Hit();
            try { return !enable || !BotSeverStateService.Restricted(__instance); }
            catch (Exception exception) { Probe.Fail(exception); return true; }
        }
    }

    private sealed class TriggerPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("BotSeverTriggerPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(Player.FirearmController), "SetTriggerPressed", typeof(bool));

        [PatchPrefix]
        private static bool Prefix(Player.FirearmController __instance, bool pressed)
        {
            Probe.Hit();
            try { return !pressed || !BotSeverStateService.FallingHands(__instance); }
            catch (Exception exception) { Probe.Fail(exception); return true; }
        }
    }

    private sealed class SurgicalTargetPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("BotSeverSurgicalTargetPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(BotSurgicalKit), nameof(BotSurgicalKit.FindDamagedPart));

        [PatchPostfix]
        private static void Postfix(BotSurgicalKit __instance)
        {
            Probe.Hit();
            try
            {
                Player player = (__instance._health as ActiveHealthController)?.Player;
                var actor = BotSeverStateService.Get(player);
                if (actor == null || actor.Policy.SeveredMask == 0) return;
                __instance._bodyPartToHeal = new Il2CppSystem.Nullable<EBodyPart>();
                __instance.Damaged = false;
                for (int leg = 0; leg < 2; leg++) if (actor.Policy.Untreated(leg))
                { __instance._bodyPartToHeal = new Il2CppSystem.Nullable<EBodyPart>(BotSeverStateService.Part(leg)); __instance.Damaged = true; return; }
                var parts = __instance.parts;
                for (int i = 0; i < parts.Length; i++)
                {
                    EBodyPart part = parts[i];
                    if (!BotSeverStateService.Severed(player, part) && __instance._health.IsBodyPartDestroyed(part))
                    { __instance._bodyPartToHeal = new Il2CppSystem.Nullable<EBodyPart>(part); __instance.Damaged = true; return; }
                }
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }
}
