using System;
using System.Collections.Generic;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using Fika.Core.Main.Players;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.World;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;
using SPTushonka.Reflection.Patching;

namespace Rupture.Fika.Ragdolls;

/// <summary>
/// Keeps the corpses of a Fika client under Rupture's control. EFT 1.3.5 stops an observed corpse's physics as soon as it
/// exists and then only plays back the positions Fika streams from the host; Rupture's own rig and stream would fight that.
/// </summary>
/// <remarks>
/// Players that were already dead when this client joined stay with Fika: the host sends no Rupture state for them.
/// </remarks>
internal static class ObservedCorpseHooks
{
    private static readonly HashSet<IntPtr> Driven = new HashSet<IntPtr>();
    private static readonly HashSet<int> DrivenIds = new HashSet<int>();
    private static HookSet _hooks;
    private static bool _spawnsDead;

    /// <summary>Corpses taken over and Fika position packets dropped in this raid.</summary>
    internal static int DrivenCorpses => Driven.Count;
    internal static int DroppedPackets { get; private set; }

    internal static void Install() => _hooks = HookSet.TryStart("Corpses of a Fika client", "Rupture cannot run next to this Fika version.",
        () => new ModulePatch[] { new ObservedDeathPatch(), new RagdollCreatedPatch(), new CorpsePositionPatch() }) ??
        throw new InvalidOperationException("The corpse hooks on Fika could not be applied; the warning above names the reason.");

    internal static void Shutdown()
    {
        _hooks?.Stop();
        _hooks = null;
        Reset();
    }

    internal static void Reset()
    {
        Driven.Clear();
        DrivenIds.Clear();
        DroppedPackets = 0;
        _spawnsDead = false;
    }

    private static bool TakesOver()
    {
        if (!ShadowRagdollWorld.Enabled) return false;
        // Without a compatible host this client simulates every corpse itself, as in solo.
        return MultiplayerRuntime.Current.IsLocalOnlyClient || (MultiplayerRuntime.Current.IsRemoteClient && !_spawnsDead);
    }

    /// <summary>Marks the corpse creation of a player whom Fika spawns dead; it reports those with an undefined damage type.</summary>
    private sealed class ObservedDeathPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("FikaObservedDeathPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(ObservedPlayer), nameof(ObservedPlayer.OnDead), typeof(EDamageType));

        [PatchPrefix]
        private static void Prefix(EDamageType damageType)
        {
            Probe.Hit();
            _spawnsDead = damageType == EDamageType.Undefined;
        }

        [PatchFinalizer]
        private static Exception Finalizer(Exception __exception)
        {
            _spawnsDead = false;
            return __exception;
        }
    }

    /// <summary>Skips the stop. Without it the corpse also never enters the playback that EFT runs every frame.</summary>
    private sealed class RagdollCreatedPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("FikaRagdollCreatedPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(ObservedCorpse), nameof(ObservedCorpse.OnRagdollCreated));

        [PatchPrefix]
        private static bool Prefix(ObservedCorpse __instance)
        {
            Probe.Hit();
            try
            {
                if (!TakesOver()) return true;
                Driven.Add(__instance.Pointer);
                return false;
            }
            catch (Exception exception) { Probe.Fail(exception); return true; }
        }
    }

    /// <summary>A position packet would start that playback after all.</summary>
    private sealed class CorpsePositionPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("FikaCorpsePositionPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(FikaClient), "OnCorpsePositionPacketReceived", typeof(CorpsePositionPacket));

        [PatchPrefix]
        private static bool Prefix(CorpsePositionPacket packet)
        {
            Probe.Hit();
            try
            {
                // Rupture's physics failed or was turned off: Fika's stream is the better source from here on.
                if (Driven.Count == 0 || !ShadowRagdollWorld.Enabled) return true;
                int id = packet.Data.Id;
                if (!DrivenIds.Contains(id))
                {
                    GameWorld world = Singleton<GameWorld>.Instance;
                    if (world == null || !world.ObservedPlayersCorpses.TryGetValue(id, out ObservedCorpse corpse) || corpse == null ||
                        !Driven.Contains(corpse.Pointer)) return true;
                    DrivenIds.Add(id);
                }
                DroppedPackets++;
                return false;
            }
            catch (Exception exception) { Probe.Fail(exception); return true; }
        }
    }
}
