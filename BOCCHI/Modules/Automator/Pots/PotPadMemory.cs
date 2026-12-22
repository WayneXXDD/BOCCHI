using System;
using System.Collections.Generic;
using System.Numerics;
using BOCCHI.Data;

namespace BOCCHI.Modules.Automator.Pots;

// Session-only. Keys are restricted to the finite authored primary pad tables.
// A failure changes priority only; it never removes a pad or marks it visited.
internal sealed class PotPadMemory
{
    internal static readonly Vector3 Corridor = new(-259.6f, 3.6823246f, 56.9f);
    internal static readonly Vector3 Ledge = new(-184f, 53.15f, 91f);
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(90);
    private readonly Dictionary<(uint Fate, Vector3 Pad), DateTimeOffset> failed = new();

    internal static bool North(uint zone, uint fate, bool bonus) =>
        !bonus && zone == ZoneData.NORTHHORN && fate == 2073;

    internal static bool Recheck(Vector3 pad, Vector3 player, Vector3? lastHint, int attempts,
        TimeSpan remaining) =>
        pad == Corridor && attempts == 2 && remaining.TotalSeconds > 45 &&
        lastHint is { } origin && PotTreasureFilter.Distance2D(origin, player) >= 60 &&
        PotTreasureFilter.Distance2D(player, pad) > 22;

    internal void Fail(uint fate, Vector3 pad, DateTimeOffset now)
    {
        foreach (var seed in PotZoneData.GetPrimaryPads(fate))
            if (seed == pad)
            {
                failed[(fate, pad)] = now;
                return;
            }
    }

    internal void Reached(uint fate, Vector3 pad) => failed.Remove((fate, pad));

    internal bool Recent(uint fate, Vector3 pad, DateTimeOffset now)
    {
        if (!failed.TryGetValue((fate, pad), out var at)) return false;
        if (now >= at && now - at < Lifetime) return true;
        failed.Remove((fate, pad));
        return false;
    }

    // Preserve compass order among healthy choices. Never override close,
    // unique or out-of-band evidence, or introduce a large extra trip.
    internal bool PreferAlternative(uint fate, List<Vector3> pads, Vector3 from,
        PotHintDistance range, DateTimeOffset now)
    {
        if (failed.Count == 0 || pads.Count < 2 ||
            range is not (PotHintDistance.BeyondFar or PotHintDistance.Far) ||
            !Recent(fate, pads[0], now)) return false;
        var length = PotTreasureFilter.Distance2D(from, pads[0]);
        if (!PotCompass.FitsDistance(length, range)) return false;
        for (int i = 1; i < pads.Count; i++)
        {
            var pad = pads[i];
            var distance = PotTreasureFilter.Distance2D(from, pad);
            if (distance > length + 150 || !PotCompass.FitsDistance(distance, range) ||
                Recent(fate, pad, now)) continue;
            pads.RemoveAt(i);
            pads.Insert(0, pad);
            return true;
        }
        return false;
    }
}
