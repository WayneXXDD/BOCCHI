using System;
using System.Collections.Generic;
using BOCCHI.Data;

namespace BOCCHI.Modules.Automator.Pots;

internal readonly record struct PotIsland(uint Territory, uint Server)
{
    public bool Valid => Server != 0 && ZoneData.IsOccultCrescentTerritory(Territory);
}

// Bind only after consecutive samples. Keep only actually observed anchors, never
// extend a stale prediction into evidence for leaving another instance.
internal sealed class PotIslands
{
    private readonly Dictionary<PotIsland, PotCycleSnapshot> observed = new();
    // Re-entry hints never enter the timer store, counters, or departure policy.
    private PotCycleSnapshot? waitEstimate;
    internal readonly PotWaitGate WaitGate = new();
    private static readonly TimeSpan WaitTolerance = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan HistoryLimit = PotCycleTracker.PotCycleInterval * 4;
    private TimeSpan crossingTime = TimeSpan.FromSeconds(45);
    private PotIsland sample;
    private PotIsland departed;
    private bool sawOutside;
    private uint enteredTerritory;
    private DateTimeOffset leftAt, due, expires, cooldown;
    private int attempts;
    private bool returnedSame;
    // Only remember one confirmed North re-entry, never a timer or assumed destination.
    private PotIsland repeatedNorth;
    private DateTimeOffset repeatedAt;
    private bool armed;
    public PotIsland Current { get; private set; }
    public bool Ready => armed && Current.Valid;
    public DateTimeOffset Cooldown => cooldown;
    private bool bound;
    public bool Travelling => departed.Valid;

    public void Cancel()
    {
        repeatedNorth = default;
        ResetTrip();
    }

    private void ResetTrip()
    {
        armed = false;
        returnedSame = false;
        attempts = 0;
        departed = default;
        sawOutside = false;
        enteredTerritory = 0;
    }

    public void Unbind(PotCycleTracker tracker)
    {
        if (bound && Current.Valid) tracker.Bind(Current.Territory, null);
        waitEstimate = null;
        WaitGate.Reset();
        bound = false;
        Current = sample = default;
        armed = false;
    }

    public bool Bind(PotCycleTracker tracker, PotIsland id, DateTimeOffset now, bool isolate = true)
    {
        if (Current == id && id.Valid && bound == isolate) return true;
        if (Current.Valid && bound != isolate) Unbind(tracker);
        if (sample != id || !id.Valid)
        {
            Unbind(tracker);
            sample = id;
            return false;
        }
        Current = id;
        bound = isolate;
        if (!bound)
        {
            repeatedNorth = default;
            return true;
        }
        if (observed.Count > 64)
        {
            var stale = new List<PotIsland>();
            foreach (var entry in observed)
                if (now - entry.Value.AnchorSpawnAt > HistoryLimit) stale.Add(entry.Key);
            foreach (var key in stale) observed.Remove(key);
        }
        observed.TryGetValue(id, out var old);
        if (old != null && Fresh(old, now)) tracker.Bind(id.Territory, old with { CurrentActivePotFateId = 0 });
        else
        {
            tracker.Bind(id.Territory, null);
            if (old != null) waitEstimate = EstimateOnReturn(old, now);
        }
        return true;
    }

    // Project one possible slot at entry, never a chain of waits. Keep the
    // original observation time so a prediction cannot extend its own lifetime.
    private static PotCycleSnapshot? EstimateOnReturn(PotCycleSnapshot old, DateTimeOffset now)
    {
        var elapsed = now - old.AnchorSpawnAt;
        var interval = PotCycleTracker.PotCycleInterval;
        if (old.IsRemoteAnchor || !old.HasPredictedNextPot || elapsed <= interval || elapsed > HistoryLimit)
            return null;

        var slots = ((elapsed - WaitTolerance).Ticks - 1) / interval.Ticks + 1;
        var delay = interval * slots;
        if (delay > HistoryLimit) return null;
        return old with
        {
            CurrentActivePotFateId = 0,
            PredictedNextPotFateId = slots % 2 == 0 ? old.AnchorPotFateId : old.PredictedNextPotFateId,
            PredictedNextSpawnAt = old.AnchorSpawnAt + delay,
        };
    }

    internal PotCycleSnapshot? WaitEstimate(PotIsland id, DateTimeOffset now, int leadMinutes)
    {
        if (!bound || Travelling || Current != id || waitEstimate is not { } hint ||
            now - hint.AnchorSpawnAt > HistoryLimit) return null;
        var remaining = hint.PredictedNextSpawnAt - now;
        return remaining >= -WaitTolerance && remaining <= TimeSpan.FromMinutes(Math.Clamp(leadMinutes, 0, 3))
            ? hint : null;
    }

    private static bool Fresh(PotCycleSnapshot s, DateTimeOffset now) =>
        s.HasPredictedNextPot && s.AnchorSpawnAt <= now.AddMinutes(1)
        && now <= s.PredictedNextSpawnAt + PotCycleTracker.PredictionStaleGrace;

    public void Observe(PotCycleSnapshot cycle, DateTimeOffset now)
    {
        if (!bound || !Current.Valid || cycle.TerritoryId != Current.Territory) return;
        if (waitEstimate is { } hint && (cycle.HasKnownAnchor || now > hint.PredictedNextSpawnAt + WaitTolerance ||
            now - hint.AnchorSpawnAt > HistoryLimit))
        {
            // A real observation, conflicting report, or missed window retires
            // this island's old phase even on a later return to the same ID.
            waitEstimate = null;
            observed.Remove(Current);
        }
        if (cycle.CurrentActivePotFateId != 0)
        {
            armed = false;
            if (!cycle.IsRemoteAnchor && cycle.CurrentActivePotFateId == cycle.AnchorPotFateId &&
                Fresh(cycle, now)) observed[Current] = cycle;
        }
    }

    public void Opened(DateTimeOffset now)
    {
        ResetTrip();
        if (!bound || !Current.Valid || now < cooldown) return;
        armed = true;
        due = now.AddSeconds(3);
        expires = now.AddMinutes(2);
    }

    public void Leaving(DateTimeOffset now, bool smart)
    {
        departed = Current;
        sawOutside = false;
        enteredTerritory = 0;
        leftAt = now;
        armed = false;
        if (smart) attempts++;
        else
        {
            attempts = 0;
            repeatedNorth = default;
        }
    }

    // A command can be accepted while the old island remains readable for many frames.
    // Only actual territory events count. Unbind also runs for transient ID loss.
    public void TerritoryChanged(PotCycleTracker tracker, uint territory)
    {
        Unbind(tracker);
        if (!Travelling || territory == 0) return;
        if (!ZoneData.IsOccultCrescentTerritory(territory))
        {
            sawOutside = true;
            enteredTerritory = 0;
        }
        else if (sawOutside)
            enteredTerritory = territory;
    }

    public bool? Arrived(DateTimeOffset now, AutomatorConfig cfg)
    {
        if (!Travelling) return null;
        if (now - leftAt > TimeSpan.FromMinutes(3)) { Cancel(); return null; }
        // Preserve the ordinary timed rotation observer. Only pot-driven
        // transfers need this additional exit / entry confirmation.
        if (!Current.Valid || (attempts > 0 && enteredTerritory != Current.Territory)) return null;
        var same = departed == Current;
        returnedSame = attempts > 0 && same;
        var changedHorn = departed.Territory != Current.Territory;
        if (attempts > 0 && bound && changedHorn && now > leftAt)
            crossingTime = TimeSpan.FromSeconds(Math.Clamp((now - leftAt).TotalSeconds, 20, 120));
        if (attempts > 0 && bound && cfg.PotRotation && cfg.PotAlternate &&
            !changedHorn && Current.Territory == ZoneData.NORTHHORN)
        {
            repeatedNorth = same ? Current : default;
            repeatedAt = now;
        }
        departed = default;
        sawOutside = false;
        enteredTerritory = 0;
        if (attempts > 0 && attempts >= Math.Clamp(cfg.PotRetries, 1, 5))
        {
            cooldown = now.AddMinutes(Math.Clamp(cfg.PotCooldown, 1, 30));
            ResetTrip();
        }
        else if (attempts > 0)
        {
            // A transfer to the other horn is already a success. Don't bounce back
            // based on a previous visit's timer before checking for a new live pot.
            armed = !changedHorn && observed.ContainsKey(Current);
            due = now.AddSeconds(same ? 10 * attempts : 15);
            expires = now.AddSeconds(90);
        }
        return same;
    }

    public uint Target(DateTimeOffset now, AutomatorConfig cfg, bool live, bool recoverCamp = false)
    {
        // An exhausted MTR camp approach can request a fresh evaluation after a
        // failed hunt. Never synthesize a chest opening or reset the trip budget.
        var recovery = !Ready && recoverCamp && bound && Current.Valid && !Travelling &&
            Current.Territory == ZoneData.SOUTHHORN && cfg.PotAlternate;
        if (!Ready && !recovery) return 0;
        if (live || (!recovery && now > expires) || now < cooldown || !cfg.PotRotation ||
            attempts >= Math.Clamp(cfg.PotRetries, 1, 5) ||
            !observed.TryGetValue(Current, out var cycle) || !Fresh(cycle, now) ||
            cycle.PredictedNextSpawnAt - now <= TimeSpan.FromMinutes(
                Math.Max(Math.Clamp(cfg.PotWait, 5, 25), cfg.PotSpawnLeadMinutes)))
        {
            armed = false;
            return 0;
        }
        if (now < due) return 0;
        // A recent same-instance result can skip a redundant probe, but it can
        // never initiate a trip or override a one-attempt North-only probe.
        var recentRepeat = attempts == 0 && cfg.PotRetries >= 2 && Current == repeatedNorth &&
            now >= repeatedAt && now - repeatedAt < PotCycleTracker.PotCycleInterval * 2;
        if (cfg.PotAlternate && (Current.Territory == ZoneData.SOUTHHORN || returnedSame || attempts >= 2 || recentRepeat))
        {
            var destination = Current.Territory == ZoneData.NORTHHORN ? ZoneData.SOUTHHORN : ZoneData.NORTHHORN;
            if (!PoorCrossing(destination, cycle.PredictedNextSpawnAt, now)) return destination;
            armed = false;
            return 0;
        }
        return Current.Territory;
    }

    // We cannot choose a server. Only veto an already requested crossing when
    // every still-current observation there is too close for travel + approach
    // or materially later than staying. Ties keep the normal exploration policy.
    private bool PoorCrossing(uint destination, DateTimeOffset here, DateTimeOffset now)
    {
        var arrival = now + crossingTime + TimeSpan.FromSeconds(30);
        var found = false;
        foreach (var (id, cycle) in observed)
        {
            if (id.Territory != destination || !Fresh(cycle, now) || cycle.AnchorSpawnAt > now ||
                cycle.PredictedNextSpawnAt <= now) continue;
            found = true;
            if (cycle.PredictedNextSpawnAt >= arrival && cycle.PredictedNextSpawnAt < here.AddMinutes(2))
                return false;
        }
        return found;
    }
}
