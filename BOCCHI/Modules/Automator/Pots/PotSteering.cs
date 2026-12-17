using System;
using System.Collections.Generic;
using System.Numerics;
using BOCCHI.Modules.AggroRange;

namespace BOCCHI.Modules.Automator.Pots;

// Per coffer hunt. Only the detached choice below crosses to the planner worker.
internal sealed class PotSteering
{
    private readonly record struct Sample(Vector3 Point, float Left, long Time);
    private readonly Sample[] samples = new Sample[17];
    private int count, cursor, failures;
    private Vector3? goal;
    private float best = float.MaxValue;
    private long nextSample, waitUntil, expires, lastPlan, lastMovement;
    private AggroDangerZone obstacle;
    private int side, rejected;
    private long banUntil;
    private IReadOnlyList<Vector3>? failedPath;
    private IReadOnlyList<AggroDangerZone>? failedZones;
    private long failedUntil;
    private float shortest = float.PositiveInfinity;
    private float previousLength = float.PositiveInfinity;
    private Vector3 previousPosition;
    public long NextScan { get; set; }
    public int Attempts => failures;
    private bool RouteProgress;
    public bool Waiting(long now) => now < waitUntil;
    public bool RecentlyMoving(long now) => lastMovement > 0 && now - lastMovement < 4000;

    public void Reset()
    {
        goal = null;
        best = float.MaxValue;
        failures = side = rejected = 0;
        expires = waitUntil = lastPlan = lastMovement = banUntil = 0;
        failedPath = null;
        failedZones = null;
        ResetSamples();
    }

    private void ResetSamples()
    {
        count = cursor = 0;
        NextScan = nextSample = 0;
        shortest = previousLength = float.PositiveInfinity;
        RouteProgress = false;
    }

    public void Begin(Vector3 destination, float distance, long now)
    {
        if (goal is not { } old || Vector3.DistanceSquared(old, destination) > 4)
        {
            Reset();
            goal = destination;
        }
        if (distance < best - 5)
        {
            best = distance;
            failures = 0;
        }
        if (now >= banUntil) rejected = 0;
    }

    // Reuse the distance along the actual mesh path at the existing threat checks.
    public void Path(IReadOnlyList<Vector3> path)
    {
        if (path.Count == 0) return;
        var length = 0f;
        for (var i = 1; i < path.Count; i++) length += Vector3.Distance(path[i - 1], path[i]);
        if (length < shortest - 1)
        {
            if (float.IsFinite(shortest) && Vector3.DistanceSquared(previousPosition, path[0]) > 1)
                RouteProgress = true;
            shortest = length;
            previousPosition = path[0];
        }
        previousLength = length;
    }

    public bool TakeProgress()
    {
        var value = RouteProgress;
        RouteProgress = false;
        return value;
    }

    // A return to a previous location is only a loop if there was substantial
    // intervening movement and neither the mesh route nor the goal got closer.
    public bool Circling(Vector3 position, long now)
    {
        if (goal is not { } target || now < nextSample) return false;
        if (count > 0 && now - nextSample > 1500) ResetSamples();
        nextSample = now + 500;
        var distance = Vector3.Distance(position, target);
        var farthest = 0f;
        for (int i = 1; i <= count; i++)
        {
            var old = samples[(cursor + samples.Length - i) % samples.Length];
            if (now - old.Time > 8500) break;
            var delta = Vector3.DistanceSquared(position, old.Point);
            if (now - old.Time >= 3500 && delta <= 4 && farthest >= 9 &&
                distance >= Vector3.Distance(old.Point, target) - 1.5f &&
                (!float.IsFinite(previousLength) || !float.IsFinite(old.Left) || previousLength >= old.Left - 3))
                return true;
            farthest = Math.Max(farthest, delta);
        }
        samples[cursor] = new(position, previousLength, now);
        cursor = (cursor + 1) % samples.Length;
        count = Math.Min(count + 1, samples.Length);
        return false;
    }

    public PotChoice Choice(long now) => new(obstacle, now < expires ? side : 0, now < banUntil ? rejected : 0);

    public void Applied(PotChoice choice, long now)
    {
        if (choice.Selected == 0) return;
        if (!PotChoice.Same(obstacle, choice.Zone))
        {
            rejected = 0;
            banUntil = 0;
        }
        obstacle = choice.Zone;
        side = choice.Selected;
        lastPlan = now;
        expires = now + 6000;
        failedPath = null;
        failedZones = null;
    }

    public void Remember(IReadOnlyList<Vector3> path, IReadOnlyList<AggroDangerZone> zones, long now)
    {
        failedPath = path;
        failedZones = zones;
        failedUntil = now + 20000;
    }

    public bool Unchanged(IReadOnlyList<Vector3> path, IReadOnlyList<AggroDangerZone> zones, long now)
    {
        if (failedZones == null || failedPath == null || now >= failedUntil) return false;
        if (failedZones.Count != zones.Count)
        {
            failedPath = null;
            failedZones = null;
            return false;
        }
        for (int i = 0; i < zones.Count; i++)
        {
            var z = zones[i];
            var old = failedZones[i];
            if (old.NameId != z.NameId || Math.Abs(z.Radius - old.Radius) > 0.1f ||
                Vector3.DistanceSquared(z.Center, old.Center) > 0.25f)
            {
                if (old.NameId == z.NameId) lastMovement = now;
                failedPath = null;
                failedZones = null;
                return false;
            }
        }
        return Equivalent(failedPath, path);
    }

    public static bool Equivalent(IReadOnlyList<Vector3> a, IReadOnlyList<Vector3> b) =>
        a.Count > 0 && b.Count > 0 && Vector3.DistanceSquared(a[0], b[0]) <= 0.25f &&
        Vector3.DistanceSquared(a[^1], b[^1]) <= 0.25f && Follows(a, b) && Follows(b, a);

    private static bool Follows(IReadOnlyList<Vector3> points, IReadOnlyList<Vector3> line)
    {
        var j = 1;
        var last = 0f;
        for (var i = 1; i < points.Count; i++)
        {
            for (; j < line.Count; j++, last = 0)
            {
                var edge = line[j] - line[j - 1];
                var t = Math.Clamp(Vector3.Dot(points[i] - line[j - 1], edge) / Math.Max(0.0001f, edge.LengthSquared()), last, 1);
                if (Vector3.DistanceSquared(points[i], line[j - 1] + t * edge) <= 0.25f)
                {
                    last = t;
                    break;
                }
            }
            if (j >= line.Count) return false;
        }
        return true;
    }

    public static Vector3 Approach(Vector3 from, Vector3 target, int attempt)
    {
        var lateral = new Vector3(target.Z - from.Z, 0, from.X - target.X);
        if (lateral.LengthSquared() < 0.01f) return target;
        var radius = attempt <= 2 ? 1.4f : 0.8f;
        return target + Vector3.Normalize(lateral) * (attempt % 2 == 1 ? radius : -radius);
    }

    public static (int Limit, int Wait) Budget(float seconds) => seconds switch
    {
        > 0 and <= 30 => (1, 500),
        > 0 and <= 90 => (2, 1000),
        > 0 and <= 180 => (3, 1500),
        _ => (4, 2500)
    };

    public bool Retry(long now, float seconds, bool threat)
    {
        var budget = Budget(seconds);
        ResetSamples();
        if (++failures > budget.Limit) return false;
        if (side != 0 && lastPlan > 0 && now - lastPlan <= 20000)
        {
            if (failures >= 2)
            {
                rejected = side;
                banUntil = now + 20000;
            }
            side = -side;
            expires = now + 6000;
            lastPlan = 0;
        }
        waitUntil = now + (threat ? budget.Wait + (RecentlyMoving(now) && seconds > 90 ? 1000 : 0) : 250);
        return true;
    }
}

// Arc winding stays stable as the player moves around the obstacle.
internal sealed class PotChoice(AggroDangerZone previous, int preferred, int forbidden)
{
    public int Selected { get; private set; }
    public AggroDangerZone Zone { get; private set; }
    public static bool Same(AggroDangerZone a, AggroDangerZone b) =>
        a.NameId == b.NameId && Vector3.DistanceSquared(a.Center, b.Center) <= 9;

    public float Cost(AggroDangerZone zone, int direction, float length)
    {
        if (!Same(zone, previous)) return length;
        if (direction == forbidden) return float.PositiveInfinity;
        return preferred != 0 && direction != preferred ? length + 5f : length;
    }

    public void Select(AggroDangerZone zone, int direction)
    {
        Zone = zone;
        Selected = direction;
    }
}
