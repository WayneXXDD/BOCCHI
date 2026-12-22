using ECommons.DalamudServices;
using System;

namespace BOCCHI.Modules.Automator;

public enum NexusModuleStatus { Unavailable, Ready }

public static class NexusModuleBridge
{
    public const string Channel = "NexusHUD.Occult";
    public static bool Call(string action)
    {
        try { return Svc.PluginInterface.GetIpcSubscriber<string, bool>(Channel).InvokeFunc(action); }
        catch (Exception e) { Svc.Log.Debug(e,"Nexus HUD unavailable"); return false; }
    }

    public static bool CanLeave(InstanceLeaveProvider provider) =>
        provider != InstanceLeaveProvider.NexusHud || Call("canLeave");

    public static NexusModuleStatus EnsureRequiredModules() =>
        Call("ready") ? NexusModuleStatus.Ready : NexusModuleStatus.Unavailable;

    public static string? EntryRequest(string command) => command switch
    {
        InstanceRotationController.NorthHornEntryCommand => "entry ocn",
        InstanceRotationController.SouthHornEntryCommand => "entry ocs",
        _ => null,
    };
}
