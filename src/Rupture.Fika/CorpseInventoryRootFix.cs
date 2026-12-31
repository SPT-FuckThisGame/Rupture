using System;
using EFT.InventoryLogic;
using Fika.Core.Main.ObservedClasses;
using Rupture.Ragdolls.Classes;

namespace Rupture.Fika;

/// <summary>
/// Fika gives an observed corpse its equipment through <c>ReplaceInventory</c>. The game replaces the inventory there, but
/// item lookups still walk the controller's old root item.
/// </summary>
internal static class CorpseInventoryRootFix
{
    internal static void Replaced(InventoryController controller)
    {
        if (controller is not ObservedInventoryController) return;
        var equipment = controller.Inventory?.Equipment;
        var previous = controller.RootItem as InventoryEquipment;
        if (equipment == null || previous == null || previous.Pointer == equipment.Pointer) return;

        // Only the lookup alias: corpse creation keeps ownership of addresses, slots and world registration.
        string oldRoot = previous.Id, newRoot = equipment.Id;
        bool updated = !string.IsNullOrEmpty(newRoot) && string.Equals(oldRoot, newRoot, StringComparison.Ordinal);
        if (updated) controller._RootItem_k__BackingField = equipment;
        foreach (EquipmentSlot slot in HeadgearDiagnostics.Slots)
        {
            Item item = equipment.GetSlot(slot)?.ContainedItem;
            if (item != null)
                HeadgearDiagnostics.Record(item.Id, $"lookup-root synchronized={updated},oldRoot={oldRoot},newRoot={newRoot}", !updated);
        }
    }
}
