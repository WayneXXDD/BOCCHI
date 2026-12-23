using BOCCHI.Data;
using BOCCHI.Enums;
using System;
using System.Numerics;

namespace BOCCHI.Modules.Automator.Pots;

internal static class PotParticipation
{
    internal static bool AllowRewardGrace(bool hunting, uint fate, uint zone)
        => hunting && PotZoneData.TryGetPotFate(fate, out var pot) && pot.TerritoryId == zone;

    // A teleport can shorten a long trip. Even assume instant access to the
    // best landing, straight-line travel at 20y/s and immediate credit at the
    // edge. Never cancel a committed approach or rely on a single progress value.
    internal static bool TooLateToDepart(bool enabled, bool committed, uint fate, uint zone,
        Vector3 player, float radius, int progress, EventProgress history, DateTimeOffset now)
    {
        if (!enabled || committed || progress is < 65 or >= 90 || history.Count < 3 ||
            !float.IsFinite(radius) || radius <= 0 ||
            !PotZoneData.TryGetPotFate(fate, out var pot) || pot.TerritoryId != zone)
            return false;
        var last = history.samples[^1];
        if (last.Progress != progress || now < last.Timestamp || now - last.Timestamp > TimeSpan.FromSeconds(2))
            return false;
        var distance = PotTreasureFilter.Distance2D(player, pot.Center);
        if (!float.IsFinite(distance) || distance <= radius + 120f) return false;

        for (int i = history.Count - 2; i >= 0; --i)
        {
            var sample = history.samples[i];
            var next = history.samples[i + 1];
            var span = (last.Timestamp - sample.Timestamp).TotalSeconds;
            if (sample.Timestamp >= next.Timestamp || sample.Progress >= next.Progress ||
                sample.Progress < 0 || !float.IsFinite(sample.Progress) || span > 12)
                return false;
            var gain = progress - sample.Progress;
            if (i > history.Count - 3 || span < 3 || gain < 8) continue;
            var remaining = (100 - progress) * span / gain;
            if (remaining > 12) return false;
            foreach (var shard in ZoneData.GetAethernets(zone))
                distance = MathF.Min(distance, PotTreasureFilter.Distance2D(shard.GetData().Destination, pot.Center));
            return (distance - radius) / 20f > remaining * 1.5;
        }
        return false;
    }

    // The FATE table can appear a tick before the player enters the event.
    // Use the normal in-event handoff only for that exact event, before travel.
    internal static bool CanJoinHere(bool hunting, bool manualTravel, bool delay, uint fate,
        uint territory, Vector3 player)
        => hunting && !manualTravel && !delay && PotZoneData.TryGetPotFate(fate, out var pot)
           && pot.TerritoryId == territory && Vector3.DistanceSquared(player, pot.Center) <= 32 * 32;
}
