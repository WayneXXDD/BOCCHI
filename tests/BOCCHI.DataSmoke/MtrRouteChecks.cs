using System.Numerics;
using BOCCHI.Pathfinding;

// No Dalamud, vnavmesh or game state. The fake controls each individual IPC
// completion so an old path can finish before, during or after StopAsync.
internal static class MtrRouteChecks
{
    private static readonly Vector3 A = Vector3.Zero;
    private static readonly Vector3 B = new(10, 0, 0);
    private static readonly Vector3 C = new(10, 0, 10);
    private static readonly Vector3 D = new(0, 0, 10);
    private static readonly Vector3 Invalid = new(0, float.NaN, 0);

    public static void Run()
    {
        MeshAndQueries();
        Movement();
        Replacement();
        StopAndLoss();
        StopDeadline();
        InteractionGuard();
        OtherOwner();
        Calculations();
        MtrOnlyClient();
        Waypoints();
        PreviewLifetime();
        Console.WriteLine("MTR-only route replay passed: ground, movement, ownership, delayed stops, replacements, zone loss, path queries and waypoint snapshots.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("MTR: " + message);
    }

    private static void MeshAndQueries()
    {
        var w = new World();
        var nav = w.Nav;
        Check(nav.Available && nav.Ready(), "ground routes should work without flight, jump data or vnavmesh");
        w.Zone++;
        Check(!nav.Ready() && !nav.Move(B, false), "old island mesh must not serve a new island");
        w.MeshZone = w.Zone;
        w.Ground = false;
        nav.Reset(true);
        Check(!nav.Ready() && !nav.Follow([A, B], false), "unfinished ground mesh must block movement");
        w.Zone = 0;
        Check(!nav.Ready() && w.Starts.Count == 0, "no territory must block movement");

        w = new World();
        nav = w.Nav;
        Check(!nav.Move(Invalid, false) && !nav.Follow([], false) && !nav.Follow([A, Invalid, B], false)
            && w.Starts.Count == 0, "invalid or empty routes reached the provider");
        Check(nav.Nearest(Invalid, 4, 8) == null && nav.Floor(Invalid, true, 2) == null
            && nav.Nearest(A, float.NaN, 8) == null && nav.Floor(B, false, -1) == null && w.Probes == 0,
            "invalid points must never be submitted for projection");
        w.Projection = B;
        Check(nav.Nearest(A, 4, 8) == B && w.LastNearest == (A, 4f, 8f), "nearest-point dimensions changed");
        Check(nav.Floor(C, false, 1.75f) == B && w.LastFloor == (C, false, 1.75f), "floor query arguments changed");
        w.Projection = null;
        Check(nav.Nearest(B, 2, 3) == null && nav.Floor(B, false, 2) == null, "no surface must stay unknown");
        w.Projection = new Vector3(float.PositiveInfinity, 0, 2);
        Check(nav.Nearest(B, 2, 3) == null && nav.Floor(B, false, 2) == null, "invalid provider coordinates leaked");
        w.Available = false;
        Check(nav.Nearest(B, 2, 3) == null && nav.Floor(B, false, 2) == null && w.Warnings.Count == 1,
            "IPC loss passed a bad coordinate or bypassed warning throttling");
    }

    private static void Movement()
    {
        var w = new World();
        var nav = w.Nav;
        w.Planning = true;
        Check(nav.Move(B, false) && nav.IsRunning && nav.IsPending && nav.IsSearching, "path calculation was treated as arrival");
        Check(nav.Move(B, false) && w.Starts.Count == 1 && w.Stops == 0, "duplicate movement restarted a route");
        w.Planning = false;
        Check(nav.IsRunning && !nav.IsPending && !nav.IsSearching, "movement was left in pending state");
        w.Leg.SetResult();
        nav.Tick();
        Check(!nav.HasWork && !nav.IsRunning && w.Stops == 0, "normal completion retained movement");
        Check(nav.Move(C, false, 73, 2.5f) && w.ApproachArgs == (w.Zone, C, 73u, 2.5f),
            "interactable approach lost its identity, zone or radius");
        w.Leg.SetException(new InvalidOperationException("approach failed"));
        nav.Tick();
        Check(!nav.HasWork && w.Warnings.Count > 0, "faulted movement was left active or went unreported");
        Check(nav.Move(D, false), "a failed approach blocked the next route");
        w.Leg.SetCanceled();
        nav.Tick();
        Check(!nav.HasWork, "cancelled movement remained active");
    }

    private static void Replacement()
    {
        var w = new World();
        var nav = w.Nav;
        Check(nav.Move(A, false), "could not submit initial route");
        var old = w.Leg;
        Check(nav.Move(B, false) && nav.Move(C, false) && nav.Move(C, false), "replacement lost while stopping");
        List<Vector3> detour = [A, C, D];
        Check(nav.Follow(detour, false), "last detour was rejected");
        detour.Clear();
        nav.Tick();
        Check(nav.IsStopping && nav.IsPending && w.Stops == 1 && w.Starts.SequenceEqual([A]),
            "rapid replacements caused competing routes");
        w.AcknowledgeStop();
        Check(w.Starts.Count == 1, "a task continuation dispatched movement outside the framework tick");
        nav.Tick();
        Check(!nav.IsStopping && w.Starts.SequenceEqual([A, D]) && w.LastPath.SequenceEqual([A, C, D]),
            "latest request or immutable waypoint snapshot was lost");
        old.SetResult();
        nav.Tick();
        Check(nav.IsRunning && w.Starts.Count == 2, "old completion interrupted the replacement");
    }

    private static void StopAndLoss()
    {
        foreach (var cause in new[] { "manual", "zone", "disconnect", "rejected stop", "same zone loading" })
        {
            var w = new World();
            var nav = w.Nav;
            Check(nav.Move(A, false) && nav.Move(B, false), "replacement setup failed");
            var old = w.Leg;
            switch (cause)
            {
                case "manual": nav.Stop(); nav.Stop(); break;
                case "zone": w.Zone++; w.MeshZone = w.Zone; break;
                case "disconnect": w.Available = false; nav.Reset(true); break;
                case "same zone loading": w.CanTravel = false; break;
                case "rejected stop":
                    w.StopGate.SetException(new InvalidOperationException("stop failed"));
                    nav.Tick();
                    Check(w.Warnings.Count > 0, "failed stop went unreported");
                    w.Now += 250;
                    nav.Tick();
                    break;
            }
            w.AcknowledgeStop();
            nav.Tick();
            old.SetResult();
            nav.Tick();
            Check(!nav.HasWork && w.Starts.SequenceEqual([A]), cause + " allowed a stale replacement");
            if (cause != "rejected stop") Check(w.Stops == 1, cause + " duplicated StopAsync");
            if (cause == "same zone loading") Check(w.Invalidations == 1 && !nav.Move(B, false),
                "same territory transfer did not invalidate old queries");
        }
        var zone = new World();
        Check(zone.Nav.Move(B, false), "zone setup failed");
        zone.Zone++;
        zone.Nav.Tick();
        Check(zone.Nav.IsStopping && zone.Stops == 1, "active route survived a zone change");
        zone.AcknowledgeStop();
        zone.Nav.Tick();
        Check(!zone.Nav.HasWork, "old zone retained movement ownership");
    }

    private static void StopDeadline()
    {
        foreach (var late in new[] { true, false })
        {
            var w = new World();
            Check(w.Nav.Move(A, false) && w.Nav.Move(B, false), "timeout setup failed");
            w.Now += 3100;
            if (late) w.Nav.Tick();
            w.AcknowledgeStop();
            w.Nav.Tick();
            Check(w.Warnings.Count == 1 && w.Starts.SequenceEqual([A]) && !w.Nav.HasWork
                && w.Nav.Move(C, false), "late acknowledgment released a stale replacement or blocked recovery");
        }
        var broken = new World();
        Check(broken.Nav.Move(A, false), "throwing stop setup failed");
        broken.ThrowStop = true;
        Check(!broken.Nav.Move(B, false), "broken IPC claimed a successful replacement");
        for (var i = 0; i < 120; i++) broken.Nav.Tick();
        Check(broken.Stops == 1, "broken StopAsync hammered on every frame");
        broken.Now += 3200;
        broken.Nav.Tick();
        Check(!broken.Nav.Ready() && broken.Stops == 2, "timed-out movement was re-enabled early");
        broken.ThrowStop = false;
        broken.Now += 2100;
        broken.Nav.Tick();
        broken.AcknowledgeStop();
        broken.Nav.Tick();
        Check(!broken.Nav.HasWork && broken.Nav.Ready() && broken.Starts.SequenceEqual([A]),
            "recovered IPC resumed an old replacement or failed to clear route");
    }

    private static void InteractionGuard()
    {
        Check(InteractionApproach.Matches(73, 73, B, B)
            && !InteractionApproach.Matches(73, 74, B, B)
            && !InteractionApproach.Matches(null, 73, C, B)
            && !InteractionApproach.Matches(73, 73, B, Invalid)
            && !InteractionApproach.Matches(73, 73, new(0, -500, 0), new(0, -500, 0)),
            "coffer approach selected an unmatched object or unusable coordinate");
    }

    private static void OtherOwner()
    {
        var manual = new World { ManualMoving = true };
        var client = new BOCCHI.NavigationClient();
        client.Select(manual.Nav, null);
        Check(!client.FollowPath([A, C], false) && manual.Starts.Count == 0 && manual.Stops == 0,
            "manual movement interrupted by a local approach");
        var w = new World { Foreign = true };
        Check(!w.Nav.Move(B, false) && !w.Nav.Follow([B, C], false), "foreign route overwritten");
        w.Nav.Stop();
        Check(w.Stops == 0 && w.Starts.Count == 0, "foreign route received stop or movement");
        w.Foreign = false;
        Check(w.Nav.Move(A, false) && w.Nav.Move(B, false), "owner race setup failed");
        w.AcknowledgeStop();
        w.Foreign = true;
        w.Nav.Tick();
        Check(!w.Nav.HasWork && w.Starts.Count == 1 && w.Stops == 1, "late replacement displaced a new owner");
    }

    private static void Calculations()
    {
        var w = new World();
        var nav = w.Nav;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Check(nav.Calculate(A, B, false, cancelled.Token).IsCanceled && w.Queries == 0, "pre-cancelled query dispatched");
        Check(nav.Calculate(Invalid, B, false, default).GetAwaiter().GetResult().Count == 0 && w.Queries == 0,
            "invalid query reached provider");
        using var cts = new CancellationTokenSource();
        var late = nav.Calculate(B, D, false, cts.Token);
        Check(w.QueryArgs == (B, D, false) && w.Token == cts.Token, "path request lost its cancellation token");
        cts.Cancel();
        w.Query.SetResult([B, C, D]);
        try { late.GetAwaiter().GetResult(); throw new InvalidOperationException("MTR: stale query succeeded"); }
        catch (OperationCanceledException) when (late.IsCanceled) { }
        var bad = nav.Calculate(A, D, false, default);
        w.Query.SetResult([A, Invalid, D]);
        Check(bad.GetAwaiter().GetResult().Count == 0, "invalid waypoint accepted");
        var failed = nav.Calculate(A, D, false, default);
        w.Query.SetException(new InvalidOperationException("mesh unavailable"));
        try { failed.GetAwaiter().GetResult(); throw new InvalidOperationException("MTR: query failure hidden"); }
        catch (InvalidOperationException e) when (e.Message == "mesh unavailable") { }
        var ok = nav.Calculate(A, D, false, default);
        w.Query.SetResult([A, B, D]);
        Check(ok.GetAwaiter().GetResult().SequenceEqual([A, B, D]) && w.Starts.Count == 0,
            "read-only query changed the route or started movement");
    }

    private static void MtrOnlyClient()
    {
        var w = new World();
        var client = new BOCCHI.NavigationClient();
        Check(!client.IsReady() && !client.PathfindAndMoveTo(B, false), "missing provider accepted movement");
        client.Select(w.Nav, null);
        Check(client.Legacy == null && client.IsReady(), "MTR required a legacy IPC subscriber");
        Check(client.PathfindAndMoveTo(C, false) && client.IsRunning(), "MTR-only client failed to move");
        var stale = client.Pathfind(A, C, false);
        client.Stop();
        Check(w.Token.IsCancellationRequested && w.Stops == 1, "stop did not cancel the client's outstanding query");
        w.Query.SetResult([A, B, C]);
        try { stale.GetAwaiter().GetResult(); throw new InvalidOperationException("MTR: stopped route returned late"); }
        catch (OperationCanceledException) when (stale.IsCanceled) { }
        w.AcknowledgeStop();
        w.Nav.Tick();
        var generation = client.Generation;
        var detached = client.Pathfind(B, C, false);
        w.Nav.Reset(true);
        client.Select(null, null);
        Check(!client.IsReady() && !client.IsRunning() && w.Token.IsCancellationRequested
            && client.Generation != generation, "detach retained a usable route or pending client query");
        w.Query.SetResult([B, C]);
        try { detached.GetAwaiter().GetResult(); throw new InvalidOperationException("MTR: detached route returned late"); }
        catch (OperationCanceledException) when (detached.IsCanceled) { }
    }

    private static void Waypoints()
    {
        var w = new World();
        var turn = new Vector3(0, 0, 0.25f);
        Check(w.Nav.Follow([A, B, C, D, turn], false), "detour setup failed");
        w.Position = Invalid;
        Check(w.Nav.Remaining().Count == 0, "invalid player coordinates advanced the route");
        w.Position = A;
        var snapshot = w.Nav.Remaining();
        Check(snapshot.SequenceEqual([B, C, D, turn]), "nearby switchback was mistaken for arrival");
        snapshot.Clear();
        w.Position = (B + C) / 2;
        Check(w.Nav.Remaining().SequenceEqual([C, D, turn]) && w.Queries == 0,
            "explicit waypoints were not trimmed locally or were mutated by a caller");
    }

    private static void PreviewLifetime()
    {
        var w = new World();
        var nav = w.Nav;
        Check(nav.Move(C, false) && w.Queries == 0, "preview ran without an avoidance request");
        w.Position = null;
        Check(nav.Remaining().Count == 0 && w.Queries == 0, "missing player triggered preview");
        w.Position = A;
        Check(nav.Remaining().Count == 0 && nav.Remaining().Count == 0 && w.Queries == 1,
            "repeated polling created concurrent previews");
        var stale = w.Query;
        var token = w.Token;
        nav.Stop();
        Check(token.IsCancellationRequested, "stop left a pending preview alive");
        w.AcknowledgeStop();
        nav.Tick();
        Check(nav.Move(D, false) && nav.Remaining().Count == 0 && w.Queries == 2, "new route lost its preview");
        stale.SetResult([A, C]);
        Check(nav.Remaining().Count == 0, "old preview replaced the current request");
        w.Query.SetResult([A, B, D]);
        Check(nav.Remaining().SequenceEqual([B, D]) && nav.Remaining().SequenceEqual([B, D]) && w.Queries == 2,
            "preview was not retained or calculated more than once");
        foreach (Vector3[] result in new Vector3[][] { [], [A, B], [A, Invalid, D] })
        {
            var bad = new World();
            Check(bad.Nav.Move(D, false) && bad.Nav.Remaining().Count == 0, "rejected preview setup failed");
            bad.Query.SetResult(result);
            Check(bad.Nav.Remaining().Count == 0 && bad.Nav.IsRunning && bad.Stops == 0,
                "empty, incomplete or non-finite preview altered movement");
        }
    }

    internal sealed class World : IMappingIpc
    {
        public readonly MtrNavigation Nav;
        public uint Zone = 1237, MeshZone = 1237;
        public Vector3? Position = A, Projection;
        public bool Ground = true, Planning, Foreign;
        public bool CanTravel = true, ThrowStop, ManualMoving, FailImmediately;
        public int Invalidations;
        public long Now = 10000;
        public bool Available { get; set; } = true;
        public readonly List<string> Warnings = [];
        public readonly List<Vector3> Starts = [];
        public Vector3[] LastPath = [];
        public int Stops, Queries, Probes;
        public (uint, Vector3, uint, float) ApproachArgs;
        public (Vector3, float, float) LastNearest;
        public (Vector3, bool, float) LastFloor;
        public (Vector3, Vector3, bool) QueryArgs;
        public CancellationToken Token;
        public TaskCompletionSource<Vector3[]> Query = new();
        public TaskCompletionSource Leg = new(), StopGate = new();
        private bool owns;

        public World() => Nav = new MtrNavigation(this, () => Zone, () => Position, Warnings.Add,
            () => CanTravel, () => Invalidations++, () => Now);
        public (uint TerritoryId, bool GroundReady, bool FlightReady, bool JumpsReady, bool IsBuilding, float Progress) Mesh()
            => (MeshZone, Ground, false, false, !Ground, Ground ? 1f : 0f);
        public bool OwnsRoute() => owns && !Leg.Task.IsCompleted && !Foreign;
        public bool Busy() => Foreign || OwnsRoute();
        public bool Moving() => ManualMoving || (Busy() && !Planning);
        public bool Searching() => Busy() && Planning;
        public Vector3? Nearest(Vector3 point, float width, float height)
        {
            if (!Available) throw new InvalidOperationException("provider went away");
            Probes++;
            LastNearest = (point, width, height);
            return Projection;
        }
        public Vector3? Floor(Vector3 point, bool allowUnreachable, float radius)
        {
            if (!Available) throw new InvalidOperationException("provider went away");
            Probes++;
            LastFloor = (point, allowUnreachable, radius);
            return Projection;
        }
        public Task<Vector3[]> Calculate(Vector3 start, Vector3 end, bool fly, CancellationToken cancellation)
        {
            Queries++;
            QueryArgs = (start, end, fly);
            Token = cancellation;
            Query = new();
            return Query.Task;
        }
        public Task Move(Vector3 point, bool fly)
        {
            Starts.Add(point);
            if (FailImmediately) return Task.FromException(new InvalidOperationException("no-local-path"));
            owns = true;
            Leg = new();
            return Leg.Task;
        }
        public Task Follow(Vector3[] points, bool fly)
        {
            LastPath = points;
            return Move(points[^1], fly);
        }
        public Task Approach(uint territory, Vector3 point, uint id, float radius)
        {
            ApproachArgs = (territory, point, id, radius);
            return Move(point, false);
        }
        public Task Stop()
        {
            Stops++;
            if (ThrowStop) throw new InvalidOperationException("StopAsync not available");
            StopGate = new();
            return StopGate.Task;
        }
        public void AcknowledgeStop()
        {
            owns = false;
            StopGate.TrySetResult();
        }
    }
}
