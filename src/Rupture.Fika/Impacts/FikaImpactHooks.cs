using System;
using System.Reflection;
using EFT;
using EFT.Ballistics;
using EFT.Interactive;
using Fika.Core.Main.ClientClasses;
using Fika.Core.Main.Players;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using Fika.Core.Networking.Packets.Backend;
using Fika.Core.Networking.Packets.Player.Common.SubPackets;
using HarmonyLib;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Rupture.Impacts;

/// <summary>
/// Hooks on Fika's own classes. Those are ordinary .NET code, also where they derive from a game class, so unlike game
/// methods they are never inlined into native callers.
/// </summary>
internal static class FikaImpactHooks
{
    private static readonly MethodInfo InformationCallback = AccessTools.DeclaredMethod(typeof(FikaServer), "OnInformationPacketReceived",
        new[] { typeof(InformationPacket), typeof(NetPeer) }) ??
        throw new MissingMethodException(typeof(FikaServer).FullName, "OnInformationPacketReceived");
    private static HookSet _hooks, _lethalImpulse;

    internal static void Install()
    {
        _hooks = HookSet.TryStart("Fika integration", "Rupture cannot run next to this Fika version.", () => new ModulePatch[]
        {
            new ClientShotPatch(), new DamageSendPatch(), new DamageReceivePatch(), new RaidStartPatch(), new ServerReceivePatch(), new ClientReceivePatch()
        }) ?? throw new InvalidOperationException("The hooks on Fika could not be applied; the warning above names the reason.");
        _lethalImpulse = HookSet.TryStart("Lethal impulse correction for Fika players", "existing impulses are unchanged.",
            () => new ModulePatch[] { new CorpseImpulseQueuePatch() });
    }

    internal static void Shutdown()
    {
        _lethalImpulse?.Stop();
        _hooks?.Stop();
        _lethalImpulse = _hooks = null;
    }

    /// <summary>Replays only the start flag; readiness counts and peer identity were processed when the request was deferred.</summary>
    internal static void ReleaseRaidStart(FikaServer server, NetPeer peer) =>
        InformationCallback.Invoke(server, new object[] { new InformationPacket { RequestStart = true }, peer });

    /// <summary>
    /// Takes a Rupture handshake out of the host's receive path: two bounds-checked byte reads for every other message.
    /// A client message is [relay flag][EPacketType]; the marker sits in the type position.
    /// </summary>
    internal static bool TakeFromClient(NetPeer peer, NetPacketReader reader)
    {
        if (reader.AvailableBytes < 2 || reader.RawData[reader.Position + 1] != FikaImpactNetwork.HandshakeMarker) return false;
        reader.SkipBytes(2);
        FikaImpactNetwork.ReceiveRaw(peer, reader);
        return true;
    }

    /// <summary>The same for a client. A server message is just [EPacketType].</summary>
    internal static bool TakeFromServer(NetPeer peer, NetPacketReader reader)
    {
        if (reader.AvailableBytes < 1 || reader.PeekByte() != FikaImpactNetwork.HandshakeMarker) return false;
        reader.SkipBytes(1);
        FikaImpactNetwork.ReceiveRaw(peer, reader);
        return true;
    }

    /// <summary>Fika's client world replaces the game's shot handling without calling it.</summary>
    private sealed class ClientShotPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("FikaClientShotPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(FikaClientGameWorld), nameof(GameWorld.ShotDelegate), typeof(Shot));

        [PatchPrefix]
        private static void Prefix(Shot shotResult, out ImpactHooks.ShotScope __state)
        {
            Probe.Hit();
            __state = default;
            try { ImpactHooks.EnterShot(shotResult, ref __state); }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchFinalizer]
        private static Exception Finalizer(Exception __exception, ImpactHooks.ShotScope __state)
        {
            try { ImpactHooks.LeaveShot(__state); }
            catch (Exception exception) { Probe.Fail(exception); }
            return __exception;
        }
    }

    /// <summary>
    /// Fika builds a damage packet only to send it at once, on the same ordered channel, so what is sent here arrives
    /// right before it.
    /// </summary>
    private sealed class DamageSendPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("FikaDamageSendPatch");

        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredConstructor(typeof(DamagePacket), new[]
        {
            typeof(int), typeof(DamageInfo), typeof(EBodyPart), typeof(EBodyPartColliderType), typeof(EArmorPlateCollider), typeof(MaterialType), typeof(float)
        }) ?? throw new MissingMethodException(typeof(DamagePacket).FullName, ".ctor");

        [PatchPrefix]
        private static void Prefix(int netId, DamageInfo damageInfo)
        {
            Probe.Hit();
            try { FikaImpactNetwork.SendDamageContext(netId, damageInfo); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    /// <summary>The owner of the victim applies the damage here; observers never do.</summary>
    private sealed class DamageReceivePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("FikaDamageReceivePatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(FikaPlayer), nameof(FikaPlayer.HandleDamagePacket), typeof(DamagePacket));

        [PatchPrefix]
        private static void Prefix(FikaPlayer __instance, DamagePacket packet, out ImpactData __state)
        {
            Probe.Hit();
            __state = ImpactStateService.Current;
            try { ImpactStateService.Current = FikaImpactNetwork.TakeDamageContext(__instance.NetId, packet.DamageType, packet.Point); }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchFinalizer]
        private static Exception Finalizer(Exception __exception, ImpactData __state)
        {
            ImpactStateService.Current = __state;
            return __exception;
        }
    }

    private sealed class RaidStartPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("FikaRaidStartPatch");

        protected override MethodBase GetTargetMethod() => InformationCallback;

        [PatchPrefix]
        private static void Prefix(FikaServer __instance, ref InformationPacket packet, NetPeer peer)
        {
            Probe.Hit();
            try { FikaImpactNetwork.BeforeInformation(__instance, ref packet, peer); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    // Skipping prefixes are the point of the next two: they consume Rupture's raw handshake before Fika's switch or any other prefix sees it.
    private sealed class ServerReceivePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("FikaServerReceivePatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(FikaServer), nameof(FikaServer.OnNetworkReceive),
            typeof(NetPeer), typeof(NetPacketReader), typeof(byte), typeof(DeliveryMethod));

        [PatchPrefix, HarmonyPriority(Priority.First)]
        private static bool Prefix(NetPeer peer, NetPacketReader reader, bool __runOriginal)
        {
            Probe.Hit();
            try { return !__runOriginal || !TakeFromClient(peer, reader); }
            catch (Exception exception) { Probe.Fail(exception); return true; }
        }
    }

    private sealed class ClientReceivePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("FikaClientReceivePatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(FikaClient), nameof(FikaClient.OnNetworkReceive),
            typeof(NetPeer), typeof(NetPacketReader), typeof(byte), typeof(DeliveryMethod));

        [PatchPrefix, HarmonyPriority(Priority.First)]
        private static bool Prefix(NetPeer peer, NetPacketReader reader, bool __runOriginal)
        {
            Probe.Hit();
            try { return !__runOriginal || !TakeFromServer(peer, reader); }
            catch (Exception exception) { Probe.Fail(exception); return true; }
        }
    }

    /// <summary>
    /// The death push of Fika's players. They override <c>Player.ApplyCorpseImpulse</c>, which the core hooks, and call this
    /// game method instead; the game itself has it inlined everywhere.
    /// </summary>
    private sealed class CorpseImpulseQueuePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("FikaCorpseImpulseQueuePatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(CorpseRagdoll), nameof(CorpseRagdoll.ApplyImpulse),
            typeof(Collider), typeof(Vector3), typeof(Vector3), typeof(float));

        [PatchPrefix]
        private static void Prefix(CorpseRagdoll __instance, out LethalImpulseExperiment.QueueState __state)
        {
            Probe.Hit();
            __state = default;
            try { __state = LethalImpulseExperiment.BeforeStockQueue(__instance); }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchPostfix]
        private static void Postfix(CorpseRagdoll __instance, Collider collider, Vector3 direction, Vector3 point, float thrust,
            LethalImpulseExperiment.QueueState __state, bool __runOriginal)
        {
            if (!__state.Observed) return;
            try { LethalImpulseExperiment.StockQueued(__instance, collider, direction, point, thrust, __state, __runOriginal); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }
}
