using System;
using System.Linq;
using System.Reflection;
using Diz.LanguageExtensions;
using EFT;
using EFT.InventoryLogic;
using EFT.InventoryLogic.Operations;
using Fika.Core.Main.ClientClasses;
using Fika.Core.Main.Components;
using Fika.Core.Main.ObservedClasses;
using Fika.Core.Main.Players;
using Fika.Core.Networking;
using Fika.Core.Networking.Packets.Generic.SubPackets;
using Rupture.Hooks;
using Rupture.Ragdolls.Classes;
using SPTushonka.Reflection.Patching;

namespace Rupture.Fika;

/// <summary>Observers of headgear on its way through Fika's inventory replication. They change no packet and no result.</summary>
internal static class HeadgearNetworkDiagnostics
{
    private static HookSet _repair, _observers;

    internal static void Install()
    {
        _repair = HookSet.TryStart("Looting of observed corpses", "headgear thrown off a corpse may stay lootable on it.",
            () => new ModulePatch[] { new ReplaceInventoryPatch() });
        _observers = HookSet.TryStart("Headgear replication audit", "headgear problems are not traced.", () => new ModulePatch[]
        {
            new ReceivePatch(), new ConvertPatch(), new StatusPatch(), new SetInventoryPatch()
        });
    }

    internal static void Shutdown()
    {
        _observers?.Stop();
        _repair?.Stop();
        _observers = _repair = null;
    }

    private static string ItemId(InventoryOperationDescriptor descriptor) => descriptor is ThrowOperationDescriptor thrown ? thrown.ItemId :
        descriptor is MoveOperationDescriptor moved ? moved.ItemId : null;

    private sealed class ReplaceInventoryPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("FikaReplaceInventoryPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(InventoryController), nameof(InventoryController.ReplaceInventory), typeof(Inventory));

        [PatchPostfix]
        private static void Postfix(InventoryController __instance)
        {
            Probe.Hit();
            try { CorpseInventoryRootFix.Replaced(__instance); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    private sealed class ReceivePatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("FikaHeadgearReceivePatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(FikaClient), "HandleInventoryPacket",
            typeof(InventoryPacket).MakeByRefType(), typeof(FikaPlayer));

        [PatchPrefix]
        private static void Prefix(in InventoryPacket packet)
        {
            Probe.Hit();
            try
            {
                string id = ItemId(packet.Descriptor);
                if (id == null) return;
                FikaPlayer player = null;
                bool registered = CoopHandler.TryGetCoopHandler(out var handler) && handler.Players.TryGetValue(packet.NetId, out player);
                if (registered && packet.Descriptor is ThrowOperationDescriptor)
                {
                    LethalHeadgearDetach.ObserveReplicatedThrow(player, id);
                    HeadgearDiagnostics.ObserveEquipment(player, "receive snapshot");
                }
                if (HeadgearDiagnostics.Tracked(id))
                    HeadgearDiagnostics.Record(id, $"receive netId={packet.NetId},operation={packet.CallbackId},registered={registered},descriptor={packet.Descriptor.GetType().Name}", !registered);
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    private sealed class ConvertPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("FikaHeadgearConvertPatch");

        protected override MethodBase GetTargetMethod() => typeof(ObservedInventoryController)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .SingleOrDefault(method => method.Name.EndsWith("CreateOperationFromDescriptor", StringComparison.Ordinal)) ??
            throw new MissingMethodException(typeof(ObservedInventoryController).FullName, "CreateOperationFromDescriptor");

        [PatchPostfix]
        private static void Postfix(InventoryOperationDescriptor descriptor, OperationCreationResult __result)
        {
            Probe.Hit();
            try
            {
                string id = ItemId(descriptor);
                if (HeadgearDiagnostics.Tracked(id))
                    HeadgearDiagnostics.Record(id, $"convert success={__result.Succeeded},error={__result.Error}", __result.Failed);
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchFinalizer]
        private static Exception Finalizer(InventoryOperationDescriptor descriptor, Exception __exception)
        {
            if (__exception == null) return null;
            try
            {
                string id = ItemId(descriptor);
                if (HeadgearDiagnostics.Tracked(id)) HeadgearDiagnostics.Record(id, $"conversion exception: {__exception}", true);
            }
            catch (Exception exception) { Probe.Fail(exception); }
            return __exception;
        }
    }

    private sealed class StatusPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("FikaHeadgearStatusPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(ClientInventoryOperationHandler),
            nameof(ClientInventoryOperationHandler.ReceiveStatusFromServer), typeof(ClientInventoryController.ServerOperationStatus));

        [PatchPrefix]
        private static void Prefix(ClientInventoryOperationHandler __instance, ClientInventoryController.ServerOperationStatus serverStatus)
        {
            Probe.Hit();
            try
            {
                if (__instance.Operation is IOneItemOperation one && one.Item1 != null && HeadgearDiagnostics.Tracked(one.Item1.Id))
                    HeadgearDiagnostics.Record(one.Item1.Id, $"server status={serverStatus.Status},operation={__instance.Operation.Id},error={serverStatus.Error},{HeadgearDiagnostics.State(one.Item1)}",
                        serverStatus.Status == EOperationStatus.Failed);
            }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }

    private sealed class SetInventoryPatch : RupturePatch
    {
        private static readonly HookProbe Probe = new HookProbe("FikaHeadgearSetInventoryPatch");

        protected override MethodBase GetTargetMethod() => Target(typeof(ObservedPlayer), nameof(ObservedPlayer.SetInventory), typeof(ItemDescriptor));

        [PatchPrefix]
        private static void Prefix(ObservedPlayer __instance)
        {
            Probe.Hit();
            try { HeadgearDiagnostics.ObserveEquipment(__instance, "before inventory replacement"); }
            catch (Exception exception) { Probe.Fail(exception); }
        }

        [PatchPostfix]
        private static void Postfix(ObservedPlayer __instance)
        {
            try { HeadgearDiagnostics.ObserveEquipment(__instance, "after inventory replacement"); }
            catch (Exception exception) { Probe.Fail(exception); }
        }
    }
}
