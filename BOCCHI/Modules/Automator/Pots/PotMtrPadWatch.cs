using System;
using System.Collections.Generic;
using System.Numerics;

namespace BOCCHI.Modules.Automator.Pots;

// Only observes unconfirmed pads during a single MTR coffer hunt. A new path
// or a different snapped endpoint is not evidence that the player advanced.
internal sealed class PotMtrPadWatch
{
    internal enum Result { Continue, Stationary, Loop }

    private Vector3? watched;
    private Vector3 idleAt, closest;
    private float best;
    private long lastSample, idleSince, leftAt;
    private int returns;
    private DateTimeOffset? firstRequest;
    private readonly Dictionary<Vector3, Vector3> blocked = new();

    internal void Pause() => watched = null;

    internal Result Observe(Vector3 target, Vector3 player, long tick, DateTimeOffset? activeRequest)
    {
        var distance = Vector3.Distance(player, target);
        if (!float.IsFinite(distance) || distance <= PotApproach.FallbackReach)
        {
            Pause();
            return Result.Continue;
        }
        if (watched != target || tick < lastSample || tick - lastSample > 5000)
        {
            watched = target;
            closest = idleAt = player;
            best = distance;
            lastSample = idleSince = tick;
            leftAt = returns = 0;
            firstRequest = activeRequest;
            return Result.Continue;
        }
        if (tick - lastSample < 500) return Result.Continue;
        lastSample = tick;
        if (Vector3.DistanceSquared(player, idleAt) > 2 * 2)
        {
            idleAt = player;
            idleSince = tick;
            firstRequest = activeRequest;
        }
        if (activeRequest is { } request)
        {
            if (!firstRequest.HasValue) idleSince = tick;
            firstRequest ??= request;
            if (tick - idleSince >= 12000 && request > firstRequest.Value)
                return Result.Stationary;
        }

        // A valid switchback may temporarily move away. Only give up after
        // two wide excursions back to the same ledge without beating the best.
        if (distance < best - 5)
        {
            best = distance;
            closest = player;
            leftAt = returns = 0;
        }
        var gap = Vector3.DistanceSquared(player, closest);
        if (gap >= 35 * 35 && leftAt == 0) leftAt = tick;
        if (gap <= 12 * 12 && leftAt != 0 && MathF.Abs(player.Y - closest.Y) <= 4)
        {
            var elapsed = tick - leftAt;
            leftAt = 0;
            if (elapsed >= 5000 && ++returns >= 2) return Result.Loop;
        }
        return Result.Continue;
    }

    internal void Remember(Vector3 pad, Vector3 from) => blocked[pad] = from;

    // PotCompass may reintroduce a blocked pad after travelling 60y. Moving
    // far back on the same bearing still leads through the same obstruction.
    internal bool SameApproach(Vector3 pad, Vector3 from)
    {
        if (!blocked.TryGetValue(pad, out var previous)) return false;
        var before = new Vector2(pad.X - previous.X, pad.Z - previous.Z);
        var now = new Vector2(pad.X - from.X, pad.Z - from.Z);
        return before.LengthSquared() > 22 * 22 && now.Length() >= before.Length() &&
            Vector2.Dot(Vector2.Normalize(before), Vector2.Normalize(now)) >= 0.8660254f;
    }
}
