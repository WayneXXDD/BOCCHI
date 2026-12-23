using BOCCHI.Modules.CeCrowdsource;
using BOCCHI.Modules.Fates;
using ECommons.DalamudServices;
using System;
using System.Linq;

namespace BOCCHI.Modules.Automator.Pots;

/// <summary>What the automator needs to know about this zone's pots right now.</summary>
public readonly record struct PotContext(
    PotCycleSnapshot Cycle,
    DateTimeOffset Now,
    uint LivePot,
    uint? StartableLivePot,
    bool PotWorkEnabled)
{
    public bool HasStartableLivePot => StartableLivePot != null;

    internal static long ReturnDelay(int seconds) => Math.Clamp(seconds, 10, 600) * 1000L;

    internal static bool Late(bool enabled, bool committed, long remaining, int progress)
        => enabled && !committed && (remaining is >= 10 and < 60 || progress is >= 90 and <= 100);

    public static PotContext Capture(AutomatorModule module, bool departure = false)
    {
        var config = module.Config;
        var now = DateTimeOffset.UtcNow;
        var cycle = module.potCycles.Get(Svc.ClientState.TerritoryType);
        var liveFate = Svc.Fates.FirstOrDefault(fate => PotZoneData.IsPotFate(fate.FateId));
        var livePot = liveFate == null ? 0u : liveFate.FateId;

        var potsOnly = module.RunMode == AutomatorRunMode.PotsAndTreasure;
        uint? startable = null;
        if (liveFate != null && (potsOnly || (config.ShouldDoFates && IsPotWanted(config, livePot))))
        {
            // Some North Horn FATEs report ~1s for their whole life, so a value
            // that low means "unknown", not "about to end".
            var remaining = liveFate.TimeRemaining;
            if (remaining < 10 || !PotTimingPolicy.ShouldSkipLivePot(config.MinPotFateMinutesRemaining, remaining))
            {
                var filter = departure && config.PotSkipLate && module.RunMode != AutomatorRunMode.Completionist &&
                             config.ShouldFarmPotChests;
                var committed = module.automator.Activity?.data.Id == livePot;
                var late = filter && Late(filter, committed, remaining, liveFate.Progress);
                if (filter && !committed && !late && liveFate.Progress is >= 65 and < 90 &&
                    Svc.Objects.LocalPlayer is { } traveler && module.TryGetModule<FatesModule>(out var source) &&
                    source != null && source.fates.TryGetValue(livePot, out var tracked))
                {
                    late = PotParticipation.TooLateToDepart(filter, committed, livePot, Svc.ClientState.TerritoryType,
                        traveler.Position, liveFate.Radius, liveFate.Progress, tracked.Progress, now);
                }
                if (!late || (Svc.Objects.LocalPlayer is { } player &&
                     PotTreasureFilter.Distance2D(player.Position, liveFate.Position) <= liveFate.Radius))
                    startable = livePot;
            }
        }

        // Pots & Treasure always waits for the next pot.
        var workEnabled = cycle.HasPredictedNextPot
                          && (potsOnly
                              || (config.ShouldDoFates
                                  && (config.ShouldFarmPotChests || config.ShouldPrepositionToPots)
                                  && IsPotWanted(config, cycle.PredictedNextPotFateId)));

        return new PotContext(cycle, now, livePot, startable, workEnabled);
    }

    public static bool IsPotWanted(AutomatorConfig config, uint potFateId)
    {
        return config.ShouldPreferPotFates
               || (config.FatesMap.TryGetValue(potFateId, out var enabled) && enabled);
    }

    /// <summary>Feeds the zone's cycle from the live pot and the crowdsource server.</summary>
    public static void UpdateCycles(AutomatorModule module)
    {
        var territory = Svc.ClientState.TerritoryType;
        if (!PotZoneData.GetPotFates(territory).Any())
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var liveFate = Svc.Fates.FirstOrDefault(fate => PotZoneData.IsPotFate(fate.FateId));
        if (liveFate != null)
        {
            var firstSeen = module.TryGetModule<FatesModule>(out var fates)
                            && fates != null
                            && fates.fates.TryGetValue(liveFate.FateId, out var tracked)
                ? tracked.SpawnedAt
                : 0;
            var spawnAt = PotTimingPolicy.ResolveSpawnTime(liveFate.StartTimeEpoch, firstSeen, now);
            module.potCycles.Update(territory, liveFate.FateId, spawnAt, now);
            return;
        }

        module.potCycles.Update(territory, 0, now, now);
        if (!module.TryGetModule<CeCrowdsourceModule>(out var crowd) || crowd == null)
        {
            return;
        }

        // The server already filters to this island; the zone server check
        // only guards against a record left over from the previous island.
        var zoneServer = CeZoneServerId.Current;
        var newest = crowd.Records
            .Where(record => record.EventType == "FATE"
                             && record.TerritoryID == territory
                             && PotZoneData.IsPotFate(record.EventID)
                             && record.LastSpawnedAt > 0
                             && (zoneServer == 0 || record.ZoneServerID == (int)zoneServer))
            .OrderByDescending(record => record.LastSpawnedAt)
            .FirstOrDefault();
        if (newest != null)
        {
            module.potCycles.TryApplyRemoteAnchor(
                territory,
                newest.EventID,
                DateTimeOffset.FromUnixTimeSeconds(newest.LastSpawnedAt),
                now);
        }
    }
}
