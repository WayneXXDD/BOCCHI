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
                if (!Fresh(entry.Value, now)) stale.Add(entry.Key);
            foreach (var key in stale) observed.Remove(key);
        }
        tracker.Bind(id.Territory, observed.TryGetValue(id, out var old) && Fresh(old, now)
            ? old with { CurrentActivePotFateId = 0 } : null);
        return true;
    }

    private static bool Fresh(PotCycleSnapshot s, DateTimeOffset now) =>
        s.HasPredictedNextPot && s.AnchorSpawnAt <= now.AddMinutes(1)
        && now <= s.PredictedNextSpawnAt + PotCycleTracker.PredictionStaleGrace;

    public void Observe(PotCycleSnapshot cycle, DateTimeOffset now)
    {
        if (!bound || !Current.Valid || cycle.TerritoryId != Current.Territory) return;
        if (cycle.CurrentActivePotFateId != 0)
        {
            armed = false;
            if (!cycle.IsRemoteAnchor && Fresh(cycle, now)) observed[Current] = cycle;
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

    public uint Target(DateTimeOffset now, AutomatorConfig cfg, bool live)
    {
        if (!Ready) return 0;
        if (live || now > expires || now < cooldown || !cfg.PotRotation ||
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
            return Current.Territory == ZoneData.NORTHHORN ? ZoneData.SOUTHHORN : ZoneData.NORTHHORN;
        return Current.Territory;
    }
}
