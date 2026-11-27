// Adapted from OhKannaDuh/BOCCHI 4.3.0.0 WalkStuckWatch (AGPL-3.0-or-later).
using System;

namespace BOCCHI.Modules.Carrots;

public sealed class CarrotWalkStuckWatch
{
    public enum Action
    {
        None,
        Nudge,
        Repath,
        GiveUp,
    }

    public readonly record struct Options(
        TimeSpan NudgeAfter,
        TimeSpan EscalateAfter,
        int MaxEscalations,
        float ProgressThreshold = 1.5f);

    private readonly Options options;
    private long? key;
    private float bestDistance = float.MaxValue;
    private DateTime startedUtc = DateTime.MinValue;
    private bool nudgeIssued;
    private int escalationCount;

    public CarrotWalkStuckWatch(Options options) => this.options = options;

    public bool NudgeIssued => nudgeIssued;

    public void Reset()
    {
        key = null;
        bestDistance = float.MaxValue;
        startedUtc = DateTime.MinValue;
        nudgeIssued = false;
        escalationCount = 0;
    }

    // After a re-route the player starts far away again; judging that against the old best distance nudged at once.
    public void RestartProgress(DateTime? utcNow = null)
    {
        bestDistance = float.MaxValue;
        startedUtc = utcNow ?? DateTime.UtcNow;
        nudgeIssued = false;
    }

    // A navigation drain pauses elapsed time without erasing the pending nudge/repath stage.
    public void DelayBy(TimeSpan duration)
    {
        if (key != null && duration > TimeSpan.Zero) startedUtc += duration;
    }

    public void CapEscalateAfter(TimeSpan maxRemaining, DateTime? utcNow = null)
    {
        if (!nudgeIssued || key == null || maxRemaining <= TimeSpan.Zero)
        {
            return;
        }

        DateTime now = utcNow ?? DateTime.UtcNow;
        DateTime naturalEscalate = startedUtc + options.EscalateAfter;
        DateTime capped = now + maxRemaining;
        if (naturalEscalate > capped)
        {
            startedUtc = capped - options.EscalateAfter;
        }
    }

    public Action Tick(long watchKey, float distance, DateTime? utcNow = null, bool pathfinding = false)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;

        if (key != watchKey)
        {
            key = watchKey;
            bestDistance = distance;
            startedUtc = now;
            nudgeIssued = false;
            escalationCount = 0;
            return Action.None;
        }

        if (pathfinding)
        {
            return Action.None;
        }

        if (distance < bestDistance - options.ProgressThreshold)
        {
            bestDistance = distance;
            startedUtc = now;
            nudgeIssued = false;
            return Action.None;
        }

        if (!nudgeIssued && now - startedUtc >= options.NudgeAfter)
        {
            nudgeIssued = true;
            return Action.Nudge;
        }

        if (now - startedUtc < options.EscalateAfter)
        {
            return Action.None;
        }

        if (options.MaxEscalations <= 0)
        {
            Reset();
            return Action.GiveUp;
        }

        if (!nudgeIssued)
        {
            return Action.None;
        }

        escalationCount++;
        if (escalationCount > options.MaxEscalations)
        {
            Reset();
            return Action.GiveUp;
        }

        startedUtc = now;
        nudgeIssued = false;
        return Action.Repath;
    }
}
