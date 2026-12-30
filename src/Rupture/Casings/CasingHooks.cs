using System;
using System.Reflection;
using EFT;
using EFT.AssetsManager;
using EFT.Ballistics;
using EFT.InventoryLogic;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Rupture.Casings;

/// <summary>Installed only on graphical peers, see <see cref="RupturePlugin"/>.</summary>
internal static class CasingHooks
{
    private static HookSet _hooks;
    internal static CasingWorld World { get; private set; }

    internal static void Install()
    {
        if (MultiplayerRuntime.Current.IsHeadless) throw new InvalidOperationException("Casing hooks cannot run on headless.");
        World = new CasingWorld();
        _hooks = HookSet.TryStart("Persistent casings", "spent casings keep the game's own behaviour.", () => new ModulePatch[]
        {
            new CasingUsedPatch(), new CasingSpawnedPatch(), new CasingActivatedPatch(), new CasingReturnPatch(),
            new CasingPoolReturnPatch(), new CasingTracePatch(), new CasingShotPatch(), new CasingInterfaceShotPatch(),
            new CasingExplosionPatch(), new CasingWorldDisposePatch(),
        });
        if (_hooks == null)
        {
            World = null;
            return;
        }
        ShadowRagdollWorld.RegisterLocalSimulation(World.HasWork, World.BeforeStep, World.Reset, World.BackendFailed, World.ReceiveCompleted, World.Present);
    }

    internal static void Shutdown()
    {
        // Returning the retained casings to their pools still goes through the patches.
        World?.Reset();
        _hooks?.Stop();
        _hooks = null;
        World = null;
    }

    private sealed class CasingUsedPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe(nameof(CasingUsedPatch));

        protected override MethodBase GetTargetMethod() => Target(typeof(AmmoPoolObject), nameof(AmmoPoolObject.SetUsed), typeof(bool));

        [PatchPostfix]
        private static void Postfix(AmmoPoolObject __instance, bool isUsed)
        {
            Probe.Hit();
            try { World.SetUsed(__instance, isUsed); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    private sealed class CasingSpawnedPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe(nameof(CasingSpawnedPatch));

        protected override MethodBase GetTargetMethod() =>
            Target(typeof(GameWorld), nameof(GameWorld.SpawnShellInTheWorld), typeof(AmmoPoolObject).MakeByRefType());

        [PatchPostfix]
        private static void Postfix(GameWorld __instance, AmmoPoolObject __result)
        {
            Probe.Hit();
            try { World.Spawn(__instance, __result); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    /// <summary>
    /// Notes an ejected casing. The callers start its auto-destroy countdown afterwards with code the compiler copied into them,
    /// so the takeover waits for the next world step.
    /// </summary>
    private sealed class CasingActivatedPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe(nameof(CasingActivatedPatch));

        protected override MethodBase GetTargetMethod() => Target(typeof(Shell), nameof(Shell.ActivatePhysics),
            typeof(Vector3), typeof(Vector3), typeof(Vector3), typeof(Vector3));

        [PatchPostfix]
        private static void Postfix(Shell __instance, Vector3 beginPoint, Vector3 velocity, Vector3 rotationVector, Vector3 weaponForward)
        {
            Probe.Hit();
            try { World.Activated(__instance, beginPoint, velocity, rotationVector, weaponForward); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    private sealed class CasingReturnPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe(nameof(CasingReturnPatch));

        protected override MethodBase GetTargetMethod() => Target(typeof(AmmoPoolObject), nameof(AmmoPoolObject.ReturnToPool));

        [PatchPrefix]
        private static bool Prefix(AmmoPoolObject __instance)
        {
            Probe.Hit();
            try { return World.AllowReturn(__instance); }
            catch (Exception exception)
            {
                Probe.Fail(exception);
                return true;
            }
        }
    }

    /// <summary>Stops a retained casing before the pool unparents its children; the GameObject overload ends in <see cref="CasingReturnPatch"/>.</summary>
    private sealed class CasingPoolReturnPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe(nameof(CasingPoolReturnPatch));

        protected override MethodBase GetTargetMethod() =>
            Target(typeof(AssetPoolObject), nameof(AssetPoolObject.ReturnToPool), typeof(AssetPoolObject), typeof(bool));

        [PatchPrefix]
        private static bool Prefix(AssetPoolObject assetPoolObject)
        {
            Probe.Hit();
            try { return World.AllowReturn(assetPoolObject as AmmoPoolObject); }
            catch (Exception exception)
            {
                Probe.Fail(exception);
                return true;
            }
        }
    }

    private sealed class CasingTracePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe(nameof(CasingTracePatch));

        protected override MethodBase GetTargetMethod() =>
            Target(typeof(Shot), nameof(EFT.Ballistics.Shot.CheckCollision), typeof(Vector3), typeof(Vector3));

        [PatchPostfix]
        private static void Postfix(Shot __instance, Vector3 prevPosition, Vector3 nextPosition, bool __result)
        {
            Probe.Hit();
            try { World.Trace(__instance, prevPosition, nextPosition, __result); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    /// <summary>Gives a launched (pooled, therefore reused) shot a new identity. Two of the calculator's interface methods call this.</summary>
    private sealed class CasingShotPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe(nameof(CasingShotPatch));

        protected override MethodBase GetTargetMethod() => Target(typeof(BallisticsCalculator), nameof(BallisticsCalculator.Shoot), typeof(Shot));

        [PatchPostfix]
        private static void Postfix(Shot shot)
        {
            Probe.Hit();
            try { World.NewShot(shot); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    /// <summary>
    /// The third interface method, the one with a visual ammo prefab, has the launch copied into it instead of calling
    /// <c>Shoot(Shot)</c>, so no shot passes both patches.
    /// </summary>
    private sealed class CasingInterfaceShotPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe(nameof(CasingInterfaceShotPatch));

        protected override MethodBase GetTargetMethod() => Target(typeof(BallisticsCalculator), "EFT.Ballistics.IBallisticsCalculator.Shoot",
            typeof(Ammo), typeof(Vector3), typeof(Vector3), typeof(int), typeof(Item), typeof(float), typeof(int), typeof(Transform), typeof(bool));

        [PatchPostfix]
        private static void Postfix(Shot __result)
        {
            Probe.Hit();
            try { World.NewShot(__result); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    private sealed class CasingExplosionPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe(nameof(CasingExplosionPatch));

        protected override MethodBase GetTargetMethod() => Target(typeof(Grenade), nameof(Grenade.Explosion),
            typeof(Grenade), typeof(IExplosiveItem), typeof(Vector3), typeof(int), typeof(IBallisticsCalculator), typeof(Item),
            typeof(Vector3), typeof(bool));

        [PatchPostfix]
        private static void Postfix(IExplosiveItem grenadeItem, Vector3 grenadePosition, Vector3 shift)
        {
            Probe.Hit();
            try { World.Explosion(grenadeItem, grenadePosition + shift); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    private sealed class CasingWorldDisposePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe(nameof(CasingWorldDisposePatch));

        protected override MethodBase GetTargetMethod() => Target(typeof(GameWorld), nameof(GameWorld.Dispose));

        [PatchPrefix]
        private static void Prefix()
        {
            Probe.Hit();
            try { World.Reset(); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }
}
