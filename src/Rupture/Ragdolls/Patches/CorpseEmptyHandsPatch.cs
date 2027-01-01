using System;
using System.Reflection;
using EFT;
using AbstractOperation = EFT.InventoryLogic.Operations.AbstractOperation;
using SPTushonka.Reflection.Patching;
using Rupture.Hooks;

namespace Rupture.Ragdolls.Patches;

/// <summary>
/// Lets a corpse with empty hands give up its headgear. The game asks <see cref="Player.HandsController"/> before every
/// inventory operation without checking that there is one. A bot killed while healing has already lost it, so the throw
/// ended in an exception that no callback reported.
/// </summary>
internal sealed class CorpseEmptyHandsPatch : RupturePatch
{
    private static readonly HookProbe Probe = new HookProbe(nameof(CorpseEmptyHandsPatch));

    protected override MethodBase GetTargetMethod() =>
        Target(typeof(Player.PlayerInventoryController), nameof(Player.PlayerInventoryController.CanExecute), typeof(AbstractOperation));

    [PatchPrefix]
    private static bool Prefix(Player.PlayerInventoryController __instance, ref bool __result)
    {
        Probe.Hit();
        try
        {
            Player player = __instance.Player;
            if (player == null || player.HandsController != null || player.HealthController?.IsAlive != false) return true;
            __result = true;
            return false;
        }
        catch (Exception error)
        {
            Probe.Fail(error);
            return true;
        }
    }
}
