using System;
using System.Collections.Generic;
using System.Numerics;

namespace BOCCHI.Modules.Automator.Pots;

public sealed class PotDefenseMount
{
    private long? next;
    public bool Request(bool mounted, long now)
    {
        if (!mounted)
        {
            next = null;
            return false;
        }
        if (next.HasValue && now < next.Value) return false;
        next = now + 750;
        return true;
    }
}

// One instance per pot navigation leg. Replacing waypoints does not start a new leg.
public sealed class PotTravel
{
    private Vector3 origin;
    private float best;
    private long since;
    private int attempts;
    public bool Blocked { get; set; }
    internal PotSteering? Steering { get; init; }
    private readonly Vector3 destination;

    public PotTravel(Vector3 start, Vector3 goal, long now)
    {
        destination = goal;
        Reset(start, now);
    }

    private static float Distance(Vector3 a, Vector3 b)
        => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    private void Reset(Vector3 position, long now)
    {
        origin = position;
        best = Distance(position, destination);
        since = now;
        attempts = 0;
    }

    public void Replanned() => attempts++;

    public bool Circling(Vector3 position, long now)
    {
        var distance = Distance(position, destination);
        if (distance < best - 1.5f || Distance(position, origin) > 8f)
            Reset(position, now);
        return attempts >= 3 && now - since >= (Distance(position, origin) < 0.5f ? 5500 : 9000);
    }

    public static bool Equivalent(IReadOnlyList<Vector3> current, IReadOnlyList<Vector3> proposed)
    {
        if (current.Count == 0 || current.Count != proposed.Count) return false;
        for (int i = 0; i < current.Count; i++)
            if (Vector3.DistanceSquared(current[i], proposed[i]) > 0.25f)
                return false;
        return true;
    }
}

public sealed class PotPassage
{
    private Vector3? goal;
    private DateTimeOffset end;
    public bool Begin(Vector3 target, DateTimeOffset now)
    {
        if (goal.HasValue) return false;
        goal = target;
        end = now.AddSeconds(15);
        return true;
    }

    public bool Active(Vector3 target, DateTimeOffset now)
    {
        if (goal is not { } old) return false;
        if (Vector3.DistanceSquared(target, old) > 4f)
        {
            goal = null;
            return false;
        }
        return now < end;
    }
}
