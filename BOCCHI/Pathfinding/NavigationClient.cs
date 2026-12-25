using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using BOCCHI.Pathfinding;
using ECommons.Automation.NeoTaskManager;
using ECommons.DalamudServices;
using Ocelot.Chain;
using Ocelot.Chain.ChainEx;
using Ocelot.IPC;

namespace BOCCHI;

// Chains and activities can outlive individual update ticks. They share one
// client, even when a plugin is unloaded or the configured provider changes.
public sealed class NavigationClient
{
    internal VNavmesh? Legacy { get; private set; }
    internal MtrNavigation? Mapping { get; private set; }
    internal bool IsStopping => Mapping?.IsStopping == true;
    private CancellationTokenSource? queries;
    private readonly object sync = new();
    internal int Generation { get; private set; }

    internal void Select(MtrNavigation? mapping, VNavmesh? legacy)
    {
        CancellationTokenSource? prior;
        lock (sync)
        {
            if (ReferenceEquals(mapping, Mapping) && ReferenceEquals(legacy, Legacy)) return;
            Mapping = mapping;
            Legacy = legacy;
            Generation++;
            prior = queries;
            queries = null;
        }
        prior?.Cancel();
        prior?.Dispose();
    }

    internal void InvalidateQueries(bool newSession = true)
    {
        CancellationTokenSource? prior;
        lock (sync)
        {
            if (newSession) Generation++;
            prior = queries;
            queries = null;
        }
        prior?.Cancel();
        prior?.Dispose();
    }

    public bool IsReady() => Mapping?.Ready() ?? Legacy?.IsReady() ?? false;
    public bool IsRunning() => Mapping?.IsRunning ?? Legacy?.IsRunning() ?? false;
    public bool IsPathfinding() => Mapping?.IsSearching ?? Legacy?.IsPathfinding() ?? false;
    public bool IsSimpleMoveInProgress() => Mapping?.IsPending ?? Legacy?.IsSimpleMoveInProgress() ?? false;
    public bool PathfindAndMoveTo(Vector3 destination, bool fly)
        => Mapping?.Move(destination, fly) ?? Legacy?.PathfindAndMoveTo(destination, fly) ?? false;

    internal bool Approach(Vector3 position, uint baseId, float range)
        => Mapping?.Move(position, false, baseId, range) ?? PathfindAndMoveTo(position, false);

    public bool FollowPath(List<Vector3> path, bool fly)
    {
        if (Mapping is { } mtr) return mtr.Follow(path, fly);
        if (Legacy is not { } legacy) return false;
        legacy.FollowPath(path, fly);
        return true;
    }

    public List<Vector3> GetWaypoints() => Mapping?.Remaining() ?? Legacy?.GetWaypoints() ?? [];
    public Vector3? FindNearestPointOnMesh(Vector3 point, float width, float height)
        => Mapping is { } mtr ? mtr.Nearest(point, width, height) : Legacy?.FindNearestPointOnMesh(point, width, height);
    public Vector3? FindPointOnFloor(Vector3 point, bool allowUnreachable, float radius)
        => Mapping is { } mtr ? mtr.Floor(point, allowUnreachable, radius) : Legacy?.FindPointOnFloor(point, allowUnreachable, radius);

    public Task<List<Vector3>> Pathfind(Vector3 start, Vector3 end, bool fly)
        => Legacy is { } legacy ? legacy.Pathfind(start, end, fly) : CalculateAsync(start, end, fly, default);

    public async Task<List<Vector3>> CalculateAsync(Vector3 start, Vector3 end, bool fly, CancellationToken token)
    {
        MtrNavigation? mapping;
        VNavmesh? legacy;
        CancellationTokenSource linked;
        lock (sync)
        {
            mapping = Mapping;
            legacy = Legacy;
            if (mapping == null && legacy == null) return [];
            queries ??= new CancellationTokenSource();
            linked = CancellationTokenSource.CreateLinkedTokenSource(queries.Token, token);
        }
        using (linked)
        {
            var cancel = linked.Token;
            cancel.ThrowIfCancellationRequested();
            if (mapping != null)
                return await mapping.Calculate(start, end, fly, cancel).ConfigureAwait(false);
            if (legacy == null) return [];
            var result = await Task.Run(() => legacy.PathfindCancelable(start, end, fly, cancel), cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            return result;
        }
    }

    public void Stop()
    {
        if (Mapping is { } mtr)
        {
            AggroAvoidanceNavigation.CancelRoute();
            mtr.Stop();
            InvalidateQueries(false);
        }
        else Legacy?.Stop();
    }
}

internal static class NavigationChain
{
    internal static Chain WaitUntilNear(this Chain chain, NavigationClient navigation, Vector3 destination, float distance)
    {
        if (navigation.Legacy is { } original) return chain.WaitUntilNear(original, destination, distance);
        var generation = navigation.Generation;
        bool Cancelled() => generation != navigation.Generation || navigation.Mapping == null;
        bool Near() => Svc.Objects.LocalPlayer is { } player && Vector3.Distance(player.Position, destination) <= distance;
        return chain
            .Then(new TaskManagerTask(() => Cancelled() || Near() || navigation.IsRunning(),
                new TaskManagerConfiguration { TimeLimitMS = 2000 }))
            .BreakIf(Cancelled)
            .Then(new TaskManagerTask(() => Cancelled() || Near() || !navigation.IsRunning(),
                new TaskManagerConfiguration { TimeLimitMS = 30000 }))
            .BreakIf(() => Cancelled() || !Near());
    }
}
