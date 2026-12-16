using System;
using System.Collections.Generic;
using System.Numerics;

namespace BOCCHI.Modules.Automator.Pots;

public sealed class PotSearchProgress
{
    private Vector3 origin;
    private PotHintDirection direction;
    private PotHintDistance distance;
    private int count;
    private int repeats;
    private readonly HashSet<Vector3> skipped = new();

    public bool Observe(Vector3 position, PotHintDirection dir, PotHintDistance range, int remaining)
    {
        if (repeats == 0 || direction != dir || distance != range || remaining < count
            || Vector3.DistanceSquared(position, origin) > 4f)
        {
            origin = position;
            repeats = 0;
        }
        direction = dir;
        distance = range;
        count = remaining;
        return ++repeats >= 3;
    }

    public void Skip(Vector3 pad)
    {
        skipped.Add(pad);
        repeats = 0;
    }

    public bool Skipped(Vector3 pad) => skipped.Contains(pad);
}

public sealed class PotDetourBudget
{
    private Vector3? destination;
    private int failures;
    private float lastBlockedDistance = float.MaxValue;
    private DateTimeOffset resumeAt;

    public bool Retrying => failures > 0;

    public bool Waiting(Vector3 target, DateTimeOffset now)
    {
        if (destination is { } previous && Vector3.DistanceSquared(previous, target) > 4f)
        {
            failures = 0;
            lastBlockedDistance = float.MaxValue;
            destination = null;
        }
        return Retrying && now < resumeAt;
    }

    public bool Exhausted(Vector3 target, DateTimeOffset now, float distance = float.MaxValue)
    {
        if (distance < lastBlockedDistance - 1.5f)
        {
            lastBlockedDistance = distance;
            failures = 0;
        }
        destination ??= target;
        resumeAt = now.AddSeconds(2);
        return ++failures > 2;
    }
}

public static class PotRecovery
{
    public static bool HoldRotation(TimeSpan remaining, bool live, bool imminent, TimeSpan untilSpawn)
    {
        var spare = remaining - TimeSpan.FromMinutes(5);
        return spare > TimeSpan.Zero && (live || (imminent && untilSpawn < spare));
    }

    public static bool RequestRotation(bool pot, bool participating, bool defense, bool inCombat, bool attacked)
        => (!pot && participating) || (defense && inCombat && attacked);

    public static string CandidateKey(uint territory, IEnumerable<uint> live, IEnumerable<uint> tracked)
        => $"{territory}:live=[{string.Join(",", new SortedSet<uint>(live))}] tracked=[{string.Join(",", new SortedSet<uint>(tracked))}]";
}
