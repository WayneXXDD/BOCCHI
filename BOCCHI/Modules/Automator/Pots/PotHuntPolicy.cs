using System;
using System.Collections.Generic;
using System.Numerics;
using BOCCHI.Data;
using BOCCHI.Enums;

namespace BOCCHI.Modules.Automator.Pots;

internal static class PotHuntPolicy
{
    internal static bool EvaluateRotation(bool smart, bool opened, bool missedReward, bool buffPresent)
        => smart && (opened || (missedReward && !buffPresent));

    internal static bool ProtectFromReturn(bool enabled, bool waitingOrSearching)
        => enabled && waitingOrSearching;

    internal static bool AllowLanding(bool enabled, uint fate, uint zone, Aethernet shard,
        bool loaded, Vector3 player, Vector3 destination)
        => enabled && loaded && shard == Aethernet.Eldergrowth && zone == ZoneData.SOUTHHORN &&
           PotZoneData.TryGetPotFate(fate, out var pot) && pot.TerritoryId == zone &&
           MathF.Abs(player.Y - destination.Y) <= 2f &&
           Vector3.DistanceSquared(player, destination) <= 6f * 6f;
}

// A wait prediction is not an encounter. Count only a live pot observed locally.
// Give the activity and the reward tracker time to catch up with FATE removal.
internal sealed class PotAttendance
{
    private uint observed;
    private bool selected, participated;
    private DateTimeOffset? missing;

    internal void Reset()
    {
        observed = 0;
        missing = null;
        selected = participated = false;
    }

    internal void Selected(uint fate)
    {
        if (observed == 0) observed = fate;
        if (observed == fate) selected = true;
    }

    internal void Joined(uint fate)
    {
        if (fate == observed) participated = true;
    }

    internal uint Observe(DateTimeOffset now, uint live, uint target, bool joined, out bool attempted)
    {
        attempted = false;
        if (observed == 0 && live == 0) return 0;
        if (live != 0 && observed != live)
        {
            Reset();
            observed = live;
        }
        if (target == observed)
        {
            selected = true;
            participated |= joined;
        }
        if (live != 0)
        {
            missing = null;
            return 0;
        }
        missing ??= now;
        if (now - missing.Value < TimeSpan.FromSeconds(5) || target == observed) return 0;
        var missed = participated ? 0u : observed;
        attempted = selected;
        Reset();
        return missed;
    }
}

// Preserve every compass candidate. Never immediately bounce back to a blocked pad.
internal sealed class PotBearingDetour
{
    private Vector3? first;
    private int changes;
    internal static bool MoveOn(int count, float distance, int retries, bool circling) =>
        count > 1 && distance > PotTreasureFilter.RevealSpotTolerance && retries >= (circling ? 2 : 3);

    internal bool Redirect(Queue<Vector3> pads, Vector3 player, int retries, TimeSpan remaining,
        bool primary = false, bool circling = false)
    {
        int threshold = !primary ? 3 : circling ? 1 : 2;
        if (retries < threshold || changes >= 2 || pads.Count < 2 || remaining.TotalSeconds < 45) return false;
        var blocked = pads.Peek();
        if (primary && (blocked == first ||
            PotTreasureFilter.Distance2D(player, blocked) <= PotTreasureFilter.RevealSpotTolerance)) return false;
        var forward = new Vector2(blocked.X - player.X, blocked.Z - player.Z);
        if (forward.LengthSquared() < 1 || !float.IsFinite(forward.LengthSquared())) return false;
        var length = forward.Length();
        var cosLimit = length * 0.9396926f; // At least 20 degrees away from the blocked line.
        var best = length + (primary ? 150f : 200f);
        Vector3? choice = null;
        foreach (var pad in pads)
        {
            if (pad == blocked || pad == first) continue;
            var delta = new Vector2(pad.X - player.X, pad.Z - player.Z);
            var distance = delta.Length();
            if (distance < 1 || distance >= best || !float.IsFinite(distance) ||
                Vector2.Dot(forward, delta) > cosLimit * distance) continue;
            choice = pad;
            best = distance;
        }
        if (choice is not { } next) return false;
        first ??= blocked;
        changes++;
        pads.Dequeue();
        var count = pads.Count;
        var moved = false;
        pads.Enqueue(next);
        for (var i = 0; i < count; ++i)
        {
            var pad = pads.Dequeue();
            if (pad == next && !moved) moved = true;
            else pads.Enqueue(pad);
        }
        pads.Enqueue(blocked);
        return true;
    }
}
