using System;
using ECommons.DalamudServices;

namespace BOCCHI.Modules.Automator;

// Only the FATE / CE automator owns this session. Moving and searching never acquire it.
internal sealed class DirectRsrControl
{
    internal const string ModeIpc = "RotationSolverReborn.ChangeOperatingMode";
    internal const string ActiveIpc = "RotationSolverReborn.AutorotationActive";
    private bool owns;
    private int offAttempts;
    private long nextCheck;

    internal bool Pending => owns;

    internal bool Update(bool combat, long now)
    {
        if (!combat)
        {
            if (!owns || (offAttempts > 0 && now < nextCheck))
                return true;

            if (SetMode(false))
            {
                Clear();
                return true;
            }

            nextCheck = now + 1000;
            if (++offAttempts >= 3)
            {
                Clear();
                Svc.Chat.PrintError("[BOCCHI] 無法確認 RSR 已關閉，請手動輸入 /rotation off。");
            }
            return true;
        }

        if (owns && offAttempts == 0 && now < nextCheck)
            return true;

        var starting = !owns;
        var recovering = offAttempts > 0;
        nextCheck = now + 1000;
        offAttempts = 0;
        var active = starting || recovering ? null : ReadActive();
        if (!starting && !recovering && active == null &&
            !Svc.Commands.Commands.ContainsKey("/rotation") && !ModeAvailable())
        {
            Svc.Chat.PrintError("[BOCCHI] RSR 已卸載，已停止自動化。");
            Clear();
            return false;
        }
        if (starting || recovering || active == false)
        {
            if (!SetMode(true))
            {
                Svc.Chat.PrintError("[BOCCHI] 無法啟動 RSR，已停止自動化。請確認 Rotation Solver Reborn 已載入。");
                return false;
            }
        }
        return true;
    }

    internal void Dispose()
    {
        if (owns && !SetMode(false))
            Svc.Chat.PrintError("[BOCCHI] 請確認 RSR 狀態，必要時輸入 /rotation off。");
        Clear();
    }

    private void Clear()
    {
        owns = false;
        offAttempts = 0;
        nextCheck = 0;
    }

    private static bool ModeAvailable()
    {
        try
        {
            return Svc.PluginInterface.GetIpcSubscriber<byte, object>(ModeIpc).HasAction;
        }
        catch (Exception ex)
        {
            Svc.Log.Debug(ex, "RSR control unavailable.");
            return false;
        }
    }

    private static bool? ReadActive()
    {
        try
        {
            var status = Svc.PluginInterface.GetIpcSubscriber<bool>(ActiveIpc);
            return status.HasFunction ? status.InvokeFunc() : null;
        }
        catch (Exception ex)
        {
            Svc.Log.Debug(ex, "RSR status unavailable.");
            return null;
        }
    }

    private bool SetMode(bool auto)
    {
        try
        {
            var mode = Svc.PluginInterface.GetIpcSubscriber<byte, object>(ModeIpc);
            if (mode.HasAction)
            {
                mode.InvokeAction(auto ? (byte)1 : (byte)0);
                owns = true;
                if (ReadActive() is not bool active || active == auto)
                    return true;
            }
        }
        catch (Exception ex)
        {
            Svc.Log.Debug(ex, "RSR IPC failed, trying the registered command.");
        }

        try
        {
            if (!Svc.Commands.ProcessCommand(auto ? "/rotation auto" : "/rotation off"))
                return false;
            owns = true;
            return ReadActive() is not bool active || active == auto;
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "RSR command failed.");
            return false;
        }
    }
}
