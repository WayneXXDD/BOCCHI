using System;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace BOCCHI.Modules.Automator.Pots;

internal sealed class PotDefense
{
    internal const uint Rampart = 7531, Guardian = 36920, Sentinel = 17, Hallowed = 30;
    internal const float Lifetime = 0.25f;
    private long nextCheck, nextRequest, nextRegular;
    private bool warned;

    internal void Reset()
    {
        nextCheck = nextRequest = nextRegular = 0;
        warned = false;
    }

    internal static bool Eligible(AutomatorConfig cfg, uint job, bool dead)
        => cfg.PotDefense && cfg.DirectRsrControl && cfg.FarmPotChests && job == 19 && !dead;

    internal static bool CanSend(bool commandAvailable, bool? active)
        => commandAvailable && active == true;

    internal static bool BlocksRegular(uint status) => status is 1191 or 3829 or 74 or 77 or 2674 or 728 or 1856;

    internal bool Poll(long now)
    {
        if (now < nextCheck) return false;
        nextCheck = now + 100;
        return true;
    }

    internal void Submitted(long now, uint action)
    {
        nextRequest = now + 400;
        nextRegular = now + 1200;
        if (action == Hallowed) nextRegular = now + 2000;
    }

    internal uint Choose(long now, AutomatorConfig cfg, uint hp, uint max,
        bool protectedNow, bool hallowedReady, uint strong, bool rampartReady)
    {
        if (!cfg.PotDefense || !cfg.DirectRsrControl || !cfg.FarmPotChests ||
            now < nextRequest || hp == 0 || max == 0 || hp > max) return 0;
        if (hallowedReady && Below(hp, max, cfg.PotHallowed)) return Hallowed;
        if (now < nextRegular || protectedNow) return 0;
        if (strong != 0 && Below(hp, max, cfg.PotGuardian)) return strong;
        return rampartReady && Below(hp, max, cfg.PotRampart) ? Rampart : 0;
    }

    private static bool Below(uint hp, uint max, int threshold)
        => hp * 100L <= max * (long)Math.Clamp(threshold, 1, 100);

    internal unsafe void Update(AutomatorConfig cfg)
    {
        var now = Environment.TickCount64;
        if (!Poll(now) || now < nextRequest) return;
        try
        {
            var player = Svc.Objects.LocalPlayer;
            if (player == null || !Eligible(cfg, player.ClassJob.RowId, player.IsDead)) return;
            var hp = player.CurrentHp;
            var max = player.MaxHp;
            if (hp == 0 || max == 0 || !Below(hp, max, Math.Max(cfg.PotRampart, Math.Max(cfg.PotGuardian, cfg.PotHallowed)))) return;

            var protectedNow = false;
            foreach (var status in player.StatusList)
            {
                if (status.StatusId == 82) return;
                if (BlocksRegular(status.StatusId))
                    protectedNow = true;
            }

            if ((protectedNow || now < nextRegular) && !Below(hp, max, cfg.PotHallowed)) return;
            var manager = ActionManager.Instance();
            if (manager == null || manager->AnimationLock > 0 || manager->ActionQueued) return;
            var emergency = Below(hp, max, cfg.PotHallowed) && manager->GetActionStatus(ActionType.Action, Hallowed) == 0;
            uint strong = 0;
            if (!emergency && !protectedNow && Below(hp, max, cfg.PotGuardian))
            {
                var adjusted = manager->GetAdjustedActionId(Sentinel);
                if ((adjusted is Guardian or Sentinel) && manager->GetActionStatus(ActionType.Action, adjusted) == 0)
                    strong = adjusted;
            }
            var action = Choose(now, cfg, hp, max, protectedNow, emergency, strong,
                !emergency && !protectedNow && strong == 0 && Below(hp, max, cfg.PotRampart) &&
                manager->GetActionStatus(ActionType.Action, Rampart) == 0);
            if (action == 0) return;

            var active = Svc.PluginInterface.GetIpcSubscriber<bool>(DirectRsrControl.ActiveIpc);
            var request = Svc.PluginInterface.GetIpcSubscriber<string, float, object>("RotationSolverReborn.ActionCommand");
            if (!CanSend(request.HasAction, active.HasFunction ? active.InvokeFunc() : null))
            {
                nextCheck = now + 500;
                return;
            }
            var name = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRow(action).Name.ExtractText();
            if (string.IsNullOrWhiteSpace(name)) return;
            request.InvokeAction(name, Lifetime);
            Submitted(now, action);
            Svc.Log.Debug($"[Pots] RSR defense requested: {action}, HP {hp}/{max}");
        }
        catch (Exception ex)
        {
            nextCheck = now + 2000;
            if (!warned) Svc.Log.Warning(ex, "[Pots] Defense unavailable, continuing normal counterattack.");
            warned = true;
        }
    }
}
