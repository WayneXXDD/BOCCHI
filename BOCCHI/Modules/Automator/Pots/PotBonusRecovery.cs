using System;
using System.Collections.Generic;
using System.Numerics;

namespace BOCCHI.Modules.Automator.Pots;

// Stop attacking immediately, but defer navigation until combat stays quiet.
// The first attack of an encounter and defensive skills are never delayed.
internal struct PotBonusDefense
{
    private long? quietSince;
    private long? resumedAt;
    internal readonly bool Muted => quietSince.HasValue;

    internal static bool CanWait(bool bonus, bool enabled, bool opening, bool reveal, PotChestFarmPhase phase) =>
        bonus && enabled && !opening && !reveal &&
        phase is PotChestFarmPhase.SearchingCandidates or PotChestFarmPhase.BlindSweep;

    internal bool WaitingForPeace(long tick, TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero) return false;
        if (resumedAt.HasValue) quietSince = tick;
        resumedAt = null;
        quietSince ??= tick;
        return tick - quietSince.Value is >= 0 and < 900;
    }

    internal bool Resume(long tick)
    {
        if (!Muted) return false;
        resumedAt ??= tick;
        if (tick - resumedAt.Value < 180) return false;
        this = default;
        return true;
    }
}

// One short-lived observation per second-chance hunt. A matching bearing is
// only a hint: the new destination must itself have a confirmed blocked path.
internal sealed class PotBonusCorridor
{
    internal enum Decision { Retry, Redirect, MoveOn }
    private readonly PotBearingDetour detour = new();
    private Vector3 origin, pad;
    private Vector2 bearing;
    private long? observed;
    private Vector3 lastPad, lastOrigin;
    private long lastTick;
    private int lastAttempt;

    internal void Forget()
    {
        observed = null;
        lastAttempt = 0;
    }

    internal Decision Blocked(Queue<Vector3> pads, Vector3 player, int attempts, long tick, TimeSpan remaining)
    {
        if (pads.Count < 2 || attempts < 1 || remaining <= TimeSpan.Zero) return Decision.Retry;
        var target = pads.Peek();
        // Steering also counts ordinary timeouts. Only actual blocked-route
        // callbacks can establish or confirm the same-corridor shortcut.
        var confirmed = lastAttempt > 0 && attempts > lastAttempt && target == lastPad &&
            tick - lastTick is > 0 and < 45000 && Math.Abs(player.Y - lastOrigin.Y) <= 4 &&
            Vector3.DistanceSquared(lastOrigin, player) <= 10 * 10;
        lastPad = target;
        lastOrigin = player;
        lastTick = tick;
        lastAttempt = attempts;
        var repeated = Repeated(player, target, confirmed, tick);
        // Reuse the existing detour cap and retain every pad on diversion.
        // Two prior failures in this corridor plus the new block qualify.
        if ((attempts == 3 || (repeated && attempts == 1)) &&
            detour.Redirect(pads, player, 3, remaining)) return Decision.Redirect;
        return repeated && confirmed ? Decision.MoveOn : Decision.Retry;
    }

    private bool Repeated(Vector3 player, Vector3 target, bool confirmed, long tick)
    {
        if (!float.IsFinite(player.LengthSquared()) || !float.IsFinite(target.LengthSquared())) return false;
        var offset = new Vector2(target.X - player.X, target.Z - player.Z);
        if (offset.LengthSquared() < 25 * 25) return false;
        var direction = Vector2.Normalize(offset);
        if (observed is { } at && tick - at is >= 0 and < 45000 &&
            Math.Abs(player.Y - origin.Y) <= 4 && Vector3.DistanceSquared(origin, player) <= 10 * 10 &&
            Vector2.Dot(direction, bearing) >= 0.9396926f) // within 20 degrees
            return Vector3.DistanceSquared(pad, target) > 4;

        if (confirmed)
        {
            origin = player;
            pad = target;
            bearing = direction;
            observed = tick;
        }
        return false;
    }
}
