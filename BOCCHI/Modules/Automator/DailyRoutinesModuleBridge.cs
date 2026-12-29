using ECommons.DalamudServices;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc.Exceptions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;

namespace BOCCHI.Modules.Automator;

public enum DailyRoutinesModuleStatus
{
    Unavailable,
    Enabling,
    Ready,
}

/// <summary>
/// DR field entry is available when its dedicated command is registered.
/// Dialogue handling remains under the user's control.
/// </summary>
public static class DailyRoutinesModuleBridge
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);
    private static readonly Dictionary<string, DateTimeOffset> loadRequestedAt = new();

    public const string PluginInternalName = "DailyRoutines";
    public const string IsModuleEnabledIpcName = "DailyRoutines.IsModuleEnabled";
    public const string LoadModuleIpcName = "DailyRoutines.LoadModule";
    public const string FieldEntryCommandModuleName = "m_23f455a4";
    public const string LeaveDutyModuleId = "m_9847479d";
    public const string EntryCommand = "/pdrfe";

    // Only the two explicit buttons toggle all eight. Automatic entry needs /pdrfe alone.
    private static readonly string[] ButtonModuleIds =
    [
        "m_bb59931e", // EnhancedOccultCrescentSupportJob
        "m_a3f904ad", // BetterMKDSupportJobList
        "m_466f2eee", // AutoHuntOccultCrescentTreasures
        FieldEntryCommandModuleName,
        "m_6f178894", // AutoCommenceDuty
        "m_b5d22f1b", // AutoNotifyOccultCrescentEvents
        "m_eb1d2b28", // PhantomJobSwitchCommand
        LeaveDutyModuleId,
    ];

    internal static IEnumerable<string> GetButtonCommands(bool enable)
    {
        foreach (var id in ButtonModuleIds)
            yield return enable ? GetLoadCommand(id) : $"/pdr unload {id}";
    }

    public static IReadOnlyList<string> RequiredModuleNames { get; } =
        new[] { FieldEntryCommandModuleName };

    public static bool CanLeave(InstanceLeaveProvider provider)
    {
        if (provider != InstanceLeaveProvider.DailyRoutines)
            return true;

        var plugin = LoadedPlugin;
        if (plugin == null) return false;
        try
        {
            var live = Svc.PluginInterface.GetIpcSubscriber<string, bool?>(IsModuleEnabledIpcName)
                .InvokeFunc(LeaveDutyModuleId);
            if (live.HasValue) return live.Value;
        }
        catch (Exception) { /* Older DR builds may not publish this gate. */ }

        // Rotation only, never on each frame. Fail closed for absent or malformed data.
        try
        {
            var parent = Svc.PluginInterface.ConfigDirectory.Parent;
            if (parent == null) return false;
            return LeaveEnabledFromConfig(parent.FullName, plugin.Version);
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "Could not verify DR leave module before rotation.");
            return false;
        }
    }

    // DR 2.3.4 moved its live configuration and can leave a stale root file behind.
    // Never grant permission to leave based on the other version's file.
    internal static bool LeaveEnabledFromConfig(string configRoot, Version version)
    {
        var path = version >= new Version(2, 3, 4)
            ? Path.Combine(configRoot, PluginInternalName, "PluginConfig.json")
            : Path.Combine(configRoot, "DailyRoutines.json");
        if (!File.Exists(path)) return false;
        using var stream = File.OpenRead(path);
        return stream.Length is > 0 and <= 8388608 && LeaveEnabled(stream);
    }

    public static bool LeaveEnabled(Stream input)
    {
        using var document = JsonDocument.Parse(input);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("ModuleEnabled", out var flags)
            && flags.ValueKind == JsonValueKind.Object
            && flags.TryGetProperty(LeaveDutyModuleId, out var value)
            && value.ValueKind == JsonValueKind.True;
    }

    public static bool IsLoaded => LoadedPlugin != null;

    private static IExposedPlugin? LoadedPlugin => Svc.PluginInterface.InstalledPlugins.FirstOrDefault(plugin =>
        string.Equals(plugin.InternalName, PluginInternalName, StringComparison.OrdinalIgnoreCase)
        && plugin.IsLoaded);

    public static string GetLoadCommand(string moduleName)
    {
        if (string.IsNullOrWhiteSpace(moduleName))
        {
            throw new ArgumentException("DailyRoutines module name cannot be empty.", nameof(moduleName));
        }

        return $"/pdr load {moduleName}";
    }

    public static bool ShouldUseCommandFallback(bool ipcAccepted) => !ipcAccepted;

    public static DailyRoutinesModuleStatus EnsureRequiredModules()
    {
        if (!IsLoaded)
        {
            loadRequestedAt.Clear();
            return DailyRoutinesModuleStatus.Unavailable;
        }

        try
        {
            // A working /pdrfe is sufficient even when the optional DR IPC is unavailable.
            if (Svc.Commands.Commands.ContainsKey(EntryCommand))
            {
                loadRequestedAt.Clear();
                return DailyRoutinesModuleStatus.Ready;
            }

            var isEnabled = Svc.PluginInterface
                .GetIpcSubscriber<string, bool?>(IsModuleEnabledIpcName);
            var loadModule = Svc.PluginInterface
                .GetIpcSubscriber<string, bool, bool>(LoadModuleIpcName);
            var now = DateTimeOffset.UtcNow;

            foreach (var moduleName in RequiredModuleNames)
            {
                bool? enabled;
                try
                {
                    enabled = isEnabled.InvokeFunc(moduleName);
                }
                catch (IpcNotReadyError)
                {
                    enabled = null;
                }
                // Module activation can precede command registration by several frames.
                if (enabled == true)
                    return DailyRoutinesModuleStatus.Enabling;

                if (!loadRequestedAt.TryGetValue(moduleName, out var requestedAt)
                    || now - requestedAt >= RetryInterval)
                {
                    loadRequestedAt[moduleName] = now;
                    var ipcAccepted = false;
                    try
                    {
                        ipcAccepted = enabled == false && loadModule.InvokeFunc(moduleName, true);
                    }
                    catch (IpcNotReadyError)
                    {
                        // /pdr can be ready one frame before every public IPC
                        // gate; the rate-limited command fallback covers that gap.
                    }

                    var commandFallback = false;
                    if (ShouldUseCommandFallback(ipcAccepted))
                    {
                        commandFallback = Svc.Commands.ProcessCommand(GetLoadCommand(moduleName));
                    }

                    Svc.Log.Info(
                        $"Requested DailyRoutines module enable: {moduleName} "
                        + $"(ipcAccepted={ipcAccepted}, commandFallback={commandFallback})");
                }

                return DailyRoutinesModuleStatus.Enabling;
            }

            return DailyRoutinesModuleStatus.Ready;
        }
        catch (IpcNotReadyError)
        {
            // InstalledPlugins can report the plugin as loaded one framework
            // tick before its call gates are registered. Keep the queued entry
            // request alive and retry instead of turning that startup race into
            // a permanent failed rotation.
            return DailyRoutinesModuleStatus.Enabling;
        }
        catch (Exception exception)
        {
            Svc.Log.Warning(exception, "DailyRoutines module IPC was unavailable while preparing pdr commands.");
            return DailyRoutinesModuleStatus.Unavailable;
        }
    }
}
