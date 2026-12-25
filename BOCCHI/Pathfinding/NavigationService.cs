global using NavigationService = BOCCHI.Pathfinding.NavigationService;
using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using BOCCHI.Modules.Pathfinder;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using Ocelot.IPC;

namespace BOCCHI.Pathfinding;

public enum NavigationPreference { Auto, MappingTheRealm, Vnavmesh }

internal readonly record struct NavigationChoice(NavigationPreference Provider, VnavmeshAvailabilityCheck Check)
{
    internal static NavigationChoice Resolve(NavigationPreference preference, VnavmeshAvailabilityCheck mtr,
        VnavmeshAvailabilityCheck vnav, bool nativeEndpoints)
    {
        if (!nativeEndpoints && mtr.IsAvailable)
            mtr = new VnavmeshAvailabilityCheck(VnavmeshAvailabilityStatus.NotLoaded, mtr.DisplayVersion);

        if (preference == NavigationPreference.MappingTheRealm || (preference == NavigationPreference.Auto
            && (mtr.IsAvailable || (!vnav.IsAvailable && mtr.Status != VnavmeshAvailabilityStatus.Missing))))
            return new(NavigationPreference.MappingTheRealm, mtr);
        return new(NavigationPreference.Vnavmesh, vnav);
    }
}

internal sealed class NavigationService : IDisposable
{
    internal static NavigationClient Current { get; } = new();
    private static NavigationChoice selected = new(NavigationPreference.Auto, new(VnavmeshAvailabilityStatus.Missing, null));
    internal static VnavmeshAvailabilityCheck Availability => selected.Check;
    internal static string DisplayName => selected.Provider switch
    {
        NavigationPreference.MappingTheRealm => "MappingTheRealm",
        NavigationPreference.Vnavmesh => "vnavmesh",
        _ => "Navigation",
    };

    internal static bool TryGet([NotNullWhen(true)] out NavigationClient? client)
    {
        client = Availability.IsAvailable ? Current : null;
        return client != null;
    }

    private readonly IDalamudPluginInterface plugin;
    private readonly PathfinderConfig config;
    private readonly Func<VNavmesh> legacy;
    private readonly MtrNavigation mtr;
    private NavigationPreference preference;
    private volatile bool refresh;
    private int mtrUnloaded;
    private long checkAfter;
    private bool disposed;

    internal NavigationService(IDalamudPluginInterface plugin, PathfinderConfig config, Func<VNavmesh> legacy)
    {
        this.plugin = plugin;
        this.config = config;
        this.legacy = legacy;
        mtr = new MtrNavigation(new MappingIpc(plugin),
            () => Svc.ClientState.TerritoryType, () => Svc.Objects.LocalPlayer?.Position,
            message => Svc.Log.Warning($"[Navigation] MappingTheRealm: {message}"), CanTravel, InvalidateSession);
        Refresh();
        plugin.ActivePluginsChanged += PluginsChanged;
        Svc.ClientState.TerritoryChanged += TerritoryChanged;
        Svc.Framework.Update += Update;
    }

    private void PluginsChanged(IActivePluginsChangedEventArgs args)
    {
        foreach (var name in args.AffectedInternalNames)
        {
            var mapping = name.Equals("MappingTheRealm", StringComparison.OrdinalIgnoreCase);
            if (mapping && args.Kind == PluginListInvalidationKind.Unloaded)
                Interlocked.Exchange(ref mtrUnloaded, 1);
            if (mapping || name.Equals("vnavmesh", StringComparison.OrdinalIgnoreCase))
                refresh = true;
        }
    }

    private void TerritoryChanged(uint id)
    {
        if (Current.Mapping != null) mtr.Reset(false);
        InvalidateSession();
    }

    private static bool CanTravel() => Svc.ClientState.IsLoggedIn
        && Svc.Objects.LocalPlayer is { IsDead: false, IsTargetable: true }
        && !Svc.Condition[ConditionFlag.BetweenAreas] && !Svc.Condition[ConditionFlag.BetweenAreas51]
        && !Svc.Condition[ConditionFlag.OccupiedInCutSceneEvent] && !Svc.Condition[ConditionFlag.OccupiedInEvent]
        && !Svc.Condition[ConditionFlag.WatchingCutscene] && !Svc.Condition[ConditionFlag.WatchingCutscene78];

    private static void InvalidateSession()
    {
        Current.InvalidateQueries();
        AggroAvoidanceNavigation.Stop();
    }

    private void Update(IFramework _)
    {
        if (disposed) return;
        if (refresh || config.NavigationProvider != preference
            || checkAfter != 0 && Environment.TickCount64 >= checkAfter)
            Refresh();
        if (Current.Mapping != null && mtr.HasWork) mtr.Tick();
    }

    private void Refresh()
    {
        refresh = false;
        // A same-version reload between two ticks still ends the old IPC session.
        if (Interlocked.Exchange(ref mtrUnloaded, 0) != 0 && Current.Mapping != null)
        {
            mtr.Reset(true);
            InvalidateSession();
        }
        preference = config.NavigationProvider;
        var absent = new VnavmeshAvailabilityCheck(VnavmeshAvailabilityStatus.Missing, null);
        var mtrStatus = absent;
        var vanilla = absent;
        foreach (var p in plugin.InstalledPlugins)
        {
            if (p.InternalName.Equals("MappingTheRealm", StringComparison.OrdinalIgnoreCase))
                mtrStatus = VnavmeshAvailabilityPolicy.Evaluate(true, p.IsLoaded && p.Version.Major >= 2, p.Version);
            if (p.InternalName.Equals(VnavmeshAvailabilityPolicy.PluginInternalName, StringComparison.OrdinalIgnoreCase))
                vanilla = VnavmeshAvailabilityPolicy.Evaluate(true, p.IsLoaded, p.Version);
        }
        var endpoints = mtrStatus.IsAvailable && mtr.Available;
        var choice = NavigationChoice.Resolve(preference, mtrStatus, vanilla, endpoints);
        checkAfter = mtrStatus.IsAvailable && !endpoints ? Environment.TickCount64 + 3000 : 0;
        if (choice == selected) return;

        // Never hand a moving route to a different engine. The owning activity
        // can request a fresh destination once the old engine has gone idle.
        if (Current.Mapping != null)
        {
            if (!mtrStatus.IsAvailable || !endpoints) mtr.Reset(true);
            else if (mtr.HasWork)
            {
                checkAfter = Environment.TickCount64 + 500;
                return;
            }
        }
        if (Current.Legacy is { } old && vanilla.IsAvailable)
        {
            try
            {
                if (old.IsRunning() || old.IsSimpleMoveInProgress() || old.IsPathfinding())
                {
                    checkAfter = Environment.TickCount64 + 500;
                    return;
                }
            }
            catch (Exception ex)
            {
                Svc.Log.Debug(ex, "[Navigation] Previous provider is no longer responding.");
            }
        }
        AggroAvoidanceNavigation.Stop();
        Current.Select(choice.Check.IsAvailable && choice.Provider == NavigationPreference.MappingTheRealm ? mtr : null,
            choice.Check.IsAvailable && choice.Provider == NavigationPreference.Vnavmesh ? legacy() : null);
        selected = choice;
        Svc.Log.Info($"[Navigation] {preference} -> {DisplayName} {choice.Check.DisplayVersion} ({choice.Check.Status})");
    }

    internal void DetachEvents()
    {
        if (disposed) return;
        disposed = true;
        plugin.ActivePluginsChanged -= PluginsChanged;
        Svc.ClientState.TerritoryChanged -= TerritoryChanged;
        Svc.Framework.Update -= Update;
        AggroAvoidanceNavigation.Stop();
        if (Current.Mapping != null) mtr.Reset(false);
    }

    public void Dispose()
    {
        DetachEvents();
        Current.Select(null, null);
        selected = new(NavigationPreference.Auto, new(VnavmeshAvailabilityStatus.Missing, null));
    }
}
