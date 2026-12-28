using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace BOCCHI.Pathfinding;

// Only framework ticks start/replace a route. The completion of an old Task
// never dispatches movement. A second Stop also drops pending replacements.
internal sealed class MtrNavigation(IMappingIpc ipc, Func<uint> territory, Func<Vector3?> player, Action<string> warn,
    Func<bool> canTravel, Action invalidateSession, Func<long>? clock = null)
{
    private long Now => clock?.Invoke() ?? Environment.TickCount64;
    private sealed record Request(uint Zone, Vector3 End, bool Fly, Vector3[]? Path, uint ObjectId, float Range);
    private Request? active;
    private Request? next;
    private Task? movement;
    private Task? stopping;
    private CancellationTokenSource? previewCancel;
    private Task<Vector3[]>? preview;
    private Vector3[]? waypoints;
    private int first;
    private long nextPreview;
    private long nextWarning;
    private long stopStarted;
    private long retryStopAt;
    private bool stopRequested;
    private bool faulted;
    private long lastMeshCheck;
    private uint meshZone;
    private bool meshReady;

    internal bool Available => ipc.Available;
    internal long Submissions { get; private set; }
    internal bool IsStopping => stopping != null || stopRequested;
    internal bool HasWork => active != null || next != null || IsStopping;
    internal bool IsRunning => next != null || (!IsStopping && movement is { IsCompleted: false });
    internal bool IsSearching => IsRunning && (next != null || OwnedStatus(false));
    internal bool IsPending => IsRunning && (next != null || !OwnedStatus(true));

    internal bool Ready()
    {
        var zone = territory();
        if (zone == 0 || faulted) return false;
        var now = Now;
        if (zone == meshZone && now - lastMeshCheck < (meshReady ? 15 : 150)) return meshReady;
        meshZone = zone;
        lastMeshCheck = now;
        meshReady = false;
        try
        {
            var status = ipc.Mesh();
            meshReady = status.TerritoryId == zone && status.GroundReady;
        }
        catch (Exception ex) { Report(ex); }
        return meshReady;
    }

    internal Vector3? Nearest(Vector3 point, float width, float height)
    {
        if (!Valid(point) || !Extent(width) || !Extent(height)) return null;
        try { return ipc.Nearest(point, width, height) is { } result && Valid(result) ? result : null; }
        catch (Exception ex) { Report(ex); return null; }
    }
    internal Vector3? Floor(Vector3 point, bool allowUnreachable, float radius)
    {
        if (!Valid(point) || !Extent(radius)) return null;
        try { return ipc.Floor(point, allowUnreachable, radius) is { } result && Valid(result) ? result : null; }
        catch (Exception ex) { Report(ex); return null; }
    }

    private static bool Extent(float value) => float.IsFinite(value) && value >= 0;

    internal async Task<List<Vector3>> Calculate(Vector3 start, Vector3 end, bool fly, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Valid(start) || !Valid(end)) return [];
        var route = await ipc.Calculate(start, end, fly, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return Array.TrueForAll(route, Valid) ? new List<Vector3>(route) : [];
    }

    internal bool Move(Vector3 point, bool fly, uint objectId = 0, float range = 0)
    {
        if (!Valid(point) || !canTravel() || !Ready()) return false;
        var request = new Request(territory(), point, fly, null, objectId, range);
        if (request == next || (next == null && IsRunning && active == request)) return true;
        return Submit(request);
    }

    internal bool Follow(List<Vector3> path, bool fly)
    {
        if (path.Count == 0 || !path.TrueForAll(Valid) || !canTravel() || !Ready()) return false;
        return Submit(new Request(territory(), path[^1], fly, path.ToArray(), 0, 0));
    }

    private bool Submit(Request request)
    {
        if (HasWork)
        {
            if (!IsStopping) Stop();
            if (IsStopping)
            {
                if (stopRequested) return false;
                next = request;
                return true;
            }
        }
        return Start(request);
    }

    // Never displace an existing route for a camp approach. Distinguish a
    // rejected submission (foreign movement, loading) from an actual failed path.
    internal bool TryMoveWhenIdle(Vector3 point, out bool submitted)
    {
        submitted = false;
        return !HasWork && Valid(point) && canTravel() && Ready()
            && Start(new Request(territory(), point, false, null, 0, 0), out submitted);
    }

    internal bool MovingTo(Vector3 point) => active?.End == point && next == null && IsRunning;

    private bool Start(Request request) => Start(request, out _);

    private bool Start(Request request, out bool submitted)
    {
        submitted = false;
        try
        {
            if (request.Zone != territory() || !Ready() || ipc.Busy() || ipc.Moving()) return false;
            var task = request.Path != null ? ipc.Follow(request.Path, request.Fly)
                : request.ObjectId != 0 ? ipc.Approach(request.Zone, request.End, request.ObjectId, request.Range)
                : ipc.Move(request.End, request.Fly);
            submitted = true;
            Submissions++;
            Observe(task);
            if (task.IsFaulted || task.IsCanceled)
            {
                if (task.Exception != null) Report(task.Exception);
                return false;
            }
            movement = task;
            active = request;
            waypoints = request.Path;
            first = 0;
            nextPreview = 0;
            return true;
        }
        catch (Exception ex) { Report(ex); return false; }
    }

    internal void Tick()
    {
        if (!HasWork) return;
        if ((next != null || !IsStopping) && (!canTravel() || next != null && next.Zone != territory()
            || !IsStopping && active != null && active.Zone != territory()))
        {
            invalidateSession();
            Reset(false);
        }
        if (IsStopping && !faulted && Now - stopStarted >= 3000) FailStop();
        if (stopRequested)
        {
            if (Now < retryStopAt) return;
            BeginStop();
            if (stopRequested) return;
        }
        if (stopping != null)
        {
            if (!stopping.IsCompleted) return;
            if (!stopping.IsCompletedSuccessfully)
            {
                if (stopping.Exception != null) Report(stopping.Exception);
                next = null;
                stopping = null;
                stopRequested = true;
                retryStopAt = Now + (faulted ? 2000 : 250);
                return;
            }
            stopping = null;
            ClearRoute();
            if (next is { } queued)
            {
                next = null;
                Start(queued);
            }
            return;
        }
        if (movement is { IsCompleted: true })
        {
            if (movement.Exception != null) Report(movement.Exception);
            ClearRoute();
        }
    }

    internal void Stop()
    {
        next = null;
        DropPreview();
        if (IsStopping || movement == null) return;
        stopStarted = Now;
        stopRequested = true;
        BeginStop();
    }

    private void BeginStop()
    {
        try
        {
            // StopAsync is scoped to the calling plugin by the MTR provider.
            // Never cancel the user's /mtr command or another plugin's route.
            if (movement is not { IsCompleted: false } && !ipc.OwnsRoute())
            {
                stopRequested = false;
                ClearRoute();
                return;
            }
            stopping = ipc.Stop();
            Observe(stopping);
            stopRequested = false;
        }
        catch (Exception ex)
        {
            next = null;
            retryStopAt = Now + (faulted ? 2000 : 250);
            Report(ex);
        }
    }

    private void FailStop()
    {
        next = null;
        if (!faulted) warn("MTR did not acknowledge StopAsync in 3s. Dropped the replacement route.");
        faulted = true;
    }

    internal void Reset(bool providerLost)
    {
        meshZone = 0;
        next = null;
        if (providerLost)
        {
            stopRequested = false;
            stopping = null;
            ClearRoute();
        }
        else Stop();
    }

    private void ClearRoute()
    {
        DropPreview();
        active = null;
        movement = null;
        faulted = false;
    }

    // MTR exposes no native remaining-waypoints API. Request a read-only
    // preview only when dynamic avoidance inspects the route. Keep native
    // MoveTo in charge of jumps and drops until a real detour is necessary.
    internal List<Vector3> Remaining()
    {
        if (active == null || next != null || !IsRunning || active.Zone != territory()
            || player() is not { } pos || !Valid(pos) || !OwnedStatus(true)) return [];
        if (waypoints == null)
        {
            if (preview == null)
            {
                if (Now < nextPreview) return [];
                nextPreview = Now + 2500;
                previewCancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    preview = ipc.Calculate(pos, active.End, active.Fly, previewCancel.Token);
                    Observe(preview);
                }
                catch (Exception ex) { DropPreview(); Report(ex); }
                return [];
            }
            if (!preview.IsCompleted) return [];
            var result = preview.IsCompletedSuccessfully && previewCancel?.IsCancellationRequested == false
                ? preview.Result : null;
            DropPreview();
            if (result == null || result.Length == 0 || !Array.TrueForAll(result, Valid)
                || Vector3.DistanceSquared(result[^1], active.End) > 9f) return [];
            waypoints = result;
        }
        // Advance along the adjacent segment only. A later switchback can pass
        // directly under the player, so a global nearest point is unsafe.
        while (first + 1 < waypoints.Length)
        {
            var from = waypoints[first];
            var segment = waypoints[first + 1] - from;
            var offset = pos - from;
            if (offset.LengthSquared() > 1f && (Vector3.Dot(offset, segment) <= 0
                || Vector3.Cross(offset, segment).LengthSquared() > 9f * segment.LengthSquared())) break;
            first++;
        }
        var remaining = new List<Vector3>(waypoints.Length - first);
        for (var i = first; i < waypoints.Length; i++) remaining.Add(waypoints[i]);
        return remaining;
    }

    private void DropPreview()
    {
        if (previewCancel != null)
        {
            if (preview is { IsCompleted: false }) previewCancel.Cancel();
            previewCancel.Dispose();
            previewCancel = null;
        }
        preview = null;
        waypoints = null;
        first = 0;
    }

    private bool OwnedStatus(bool moving)
    {
        try { return ipc.OwnsRoute() && (moving ? ipc.Moving() : ipc.Searching()); }
        catch (Exception ex) { Report(ex); return false; }
    }

    private void Report(Exception error)
    {
        var now = Now;
        if (now < nextWarning) return;
        nextWarning = now + 5000;
        warn(error.GetBaseException().Message);
    }

    private static bool Valid(Vector3 point) => float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z);
    private static void Observe(Task task)
    {
        if (!task.IsCompletedSuccessfully)
            _ = task.ContinueWith(static t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
