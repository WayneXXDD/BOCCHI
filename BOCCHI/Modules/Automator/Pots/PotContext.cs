using BOCCHI.Modules.CeCrowdsource;
using BOCCHI.Modules.CriticalEncounters;
using BOCCHI.Modules.Fates;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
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
    internal bool IsWaitEstimate { get; init; }

    // Called only for the idle pre-position activity and its validity check.
    // Cutoffs, live participation, UI timers and rotation use Capture unchanged.
    internal static PotContext CaptureForWait(AutomatorModule module)
    {
        var context = Capture(module);
        var config = module.Config;
        var potsOnly = module.RunMode == AutomatorRunMode.PotsAndTreasure;
        if (context.LivePot != 0 || context.Cycle.HasKnownAnchor || !module.SmartPots ||
            (!potsOnly && (!config.ShouldDoFates || !config.ShouldPrepositionToPots))) return context;

        var id = module.Islands.Current;
        if (id.Territory != Svc.ClientState.TerritoryType ||
            module.Islands.WaitEstimate(id, context.Now, config.PotSpawnLeadMinutes) is not { } estimate ||
            id.Server != CeZoneServerId.Current || (!potsOnly && (!IsPotWanted(config, estimate.PredictedNextPotFateId)
                || module.Islands.WaitGate.ShouldYield(module, Environment.TickCount64))))
            return context;

        return context with { Cycle = estimate, PotWorkEnabled = true, IsWaitEstimate = true };
    }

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

// Only a speculative wait in Full mode can yield here. Read existing managed
// trackers at most twice a second, including while the wait chain is running.
internal sealed class PotWaitGate
{
    private long next;
    private bool alternative;

    internal void Reset()
    {
        next = 0;
        alternative = false;
    }

    internal bool ShouldYield(AutomatorModule module, long tick)
        => ShouldYield(module, tick, HasAlternative);

    internal bool ShouldYield<T>(T source, long tick, Func<T, bool> hasAlternative)
    {
        if (tick >= next)
        {
            next = tick + 500;
            alternative = hasAlternative(source);
        }
        return alternative;
    }

    private static bool HasAlternative(AutomatorModule module)
    {
        var cfg = module.Config;
        if (module.TryGetModule<FatesModule>(out var fates) && fates != null)
            foreach (var fate in fates.fates.Values)
                if (WantsFate(cfg, fate.Id, fate.CurrentProgress)) return true;

        if (!cfg.ShouldDoCriticalEncounters ||
            !module.TryGetModule<CriticalEncountersModule>(out var ce) || ce == null) return false;
        // The normal selector checks enabled IDs, transit and registration
        // time. Avoid asking for its config map when registration is closed.
        foreach (var ev in ce.CriticalEncounters.Values)
            if (ev.EventType < 4 && ev.State == DynamicEventState.Register)
                return Automator.TryFindStartableCriticalEncounter(module, ce, out _, out _);
        return false;
    }

    // FatesMap constructs a full dictionary on each access. Only check the
    // live event's switch. Tracker membership, not the unreliable North timer,
    // determines liveness just like the normal FATE selector.
    internal static bool WantsFate(AutomatorConfig cfg, uint id, byte progress)
    {
        if (progress >= 100 || FateSelectionPolicy.ShouldSkipByProgress(cfg.MaxFateProgressPercent, progress))
            return false;
        return id switch
        {
            1962 => cfg.ShouldDoRoughWaters,
            1963 => cfg.ShouldDoTheGoldenGuardian,
            1964 => cfg.ShouldDoKingOfTheCrescent,
            1965 => cfg.ShouldDoTheWingedTerror,
            1966 => cfg.ShouldDoAnUnendingDuty,
            1967 => cfg.ShouldDoBrainDrain,
            1968 => cfg.ShouldDoADelicateBalance,
            1969 => cfg.ShouldDoSwornToSoil,
            1970 => cfg.ShouldDoAPryingEye,
            1971 => cfg.ShouldDoFatalAllure,
            1972 => cfg.ShouldDoServingDarkness,
            2074 => cfg.ShouldDoNorthHornFate2074,
            2075 => cfg.ShouldDoNorthHornFate2075,
            2076 => cfg.ShouldDoNorthHornFate2076,
            2077 => cfg.ShouldDoNorthHornFate2077,
            2078 => cfg.ShouldDoNorthHornFate2078,
            2079 => cfg.ShouldDoNorthHornFate2079,
            2080 => cfg.ShouldDoNorthHornFate2080,
            2081 => cfg.ShouldDoNorthHornFate2081,
            2082 => cfg.ShouldDoNorthHornFate2082,
            2083 => cfg.ShouldDoNorthHornFate2083,
            2084 => cfg.ShouldDoNorthHornFate2084,
            _ => false,
        };
    }
}
