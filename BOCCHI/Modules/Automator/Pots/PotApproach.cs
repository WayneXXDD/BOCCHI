using System;
using System.Numerics;

namespace BOCCHI.Modules.Automator.Pots;

// Based on OhKannaDuh/BOCCHI 4.5.0.1 PotTreasureIds and PotTreasureHintTracker.
// A reveal is personal, but the objects themselves are visible to everyone.
public sealed record PotReveal(Vector3 Origin, uint Territory, DateTimeOffset At)
{
    public bool Matches(Vector3 chest, uint territory, DateTimeOffset now) =>
        territory == Territory && now >= At && now - At < TimeSpan.FromMinutes(10)
        && PotTreasureFilter.Distance2D(Origin, chest) <= 28f;
}

public static class PotApproach
{
    public const float Reach = 2f;
    public const float FallbackReach = 3.5f;
    public const int RetryLimit = 2;

    public static bool WaitForTarget(bool visible, DateTimeOffset now, ref DateTimeOffset? missingSince)
    {
        if (visible)
        {
            missingSince = null;
            return false;
        }
        missingSince ??= now;
        return now - missingSince.Value < TimeSpan.FromSeconds(1);
    }

    public static bool CrossesOtherFate(uint current, uint source, bool escorting) =>
        escorting && current != 0 && current != source;

    public static bool CanWalkIn(float distance, float height, bool idle, bool triedMesh) =>
        triedMesh && idle && distance > Reach && distance <= 4f && MathF.Abs(height) <= 1.5f;

    public static bool CanOpen(float distance, bool stalled) =>
        distance <= Reach || (stalled && distance <= FallbackReach);
}


public enum PotPathDecision { Continue, Replan, Exhausted }

public sealed class PotPathWatch
{
    public int Retries => pathRetries;
    public Vector3? Target => watchTarget;

    public PotPathDecision Observe(Vector3 target, float distance, DateTimeOffset now, bool paused, bool moving)
    {
        if (!IsStuck(target, distance, now, paused, moving))
            return PotPathDecision.Continue;
        if (pathRetries >= PotApproach.RetryLimit)
            return PotPathDecision.Exhausted;
        pathRetries++;
        watchImprovedAt = now;
        watchIdleSince = null;
        watchBestDistance = distance;
        return PotPathDecision.Replan;
    }
    private DateTimeOffset? watchIdleSince;
    private DateTimeOffset watchImprovedAt;
    private float watchBestDistance = float.MaxValue;
    private Vector3? watchTarget;
    public bool WalkedIn { get; set; }
    private int pathRetries;
    private static readonly TimeSpan IdleStuckWindow = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan StuckWindow = TimeSpan.FromSeconds(20);
    private bool IsStuck(Vector3 target, float distance, DateTimeOffset now, bool paused, bool moving)
    {
        if (watchTarget is not { } watched || Vector3.Distance(watched, target) > 2f)
        {
            pathRetries = 0;
            WalkedIn = false;
            watchTarget = target;
            watchBestDistance = distance;
            watchImprovedAt = now;
            watchIdleSince = null;
            return false;
        }

        if (distance < watchBestDistance - 1.5f)
        {
            watchBestDistance = distance;
            watchImprovedAt = now;
        }

        if (paused)
        {
            watchImprovedAt = now;
            watchIdleSince = null;
            return false;
        }

        if (!moving)
        {
            watchIdleSince ??= now;
            if (now - watchIdleSince.Value >= IdleStuckWindow && now - watchImprovedAt >= IdleStuckWindow)
            {
                return true;
            }
        }
        else
        {
            watchIdleSince = null;
        }

        return now - watchImprovedAt >= StuckWindow;
    }

    public void Reset()
    {
        pathRetries = 0;
        WalkedIn = false;
        watchTarget = null;
        watchBestDistance = float.MaxValue;
        watchIdleSince = null;
    }
}
