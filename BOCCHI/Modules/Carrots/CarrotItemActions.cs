using Dalamud.Game.ClientState.Conditions;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using System;

namespace BOCCHI.Modules.Carrots;

internal static unsafe class CarrotItemActions
{
    internal static bool Ready
    {
        get
        {
            var player = Svc.Objects.LocalPlayer;
            var manager = ActionManager.Instance();
            return player != null && manager != null && CarrotItemUsePolicy.Ready(
                Player.Mounted || Svc.Condition[ConditionFlag.RidingPillion],
                Svc.Condition[ConditionFlag.Mounting] || Svc.Condition[ConditionFlag.Mounting71]
                    || Svc.Condition[ConditionFlag.MountOrOrnamentTransition],
                Player.IsJumping, player.IsCasting, Svc.Condition[ConditionFlag.InCombat],
                manager->AnimationLock);
        }
    }

    internal static bool ItemCastStarted =>
        Svc.Objects.LocalPlayer is { IsCasting: true } player
        && (player.CastActionType == (byte)ActionType.Item || player.CastActionId == 48096);

    internal static bool TryUse()
    {
        try
        {
            var agent = AgentInventoryContext.Instance();
            if (agent == null)
            {
                Svc.Log.Warning("Carrot hunt: inventory action agent unavailable; waiting before retrying Fortune Carrot.");
                return false;
            }
            long result = agent->UseItem(48096);
            if (result is 0 or 1) return true;
            Svc.Log.Warning($"Carrot hunt: Fortune Carrot request returned {result}; waiting for confirmation before retrying.");
        }
        catch (Exception exception)
        {
            Svc.Log.Warning(exception, "Carrot hunt: Fortune Carrot request failed.");
        }
        return false;
    }
}
