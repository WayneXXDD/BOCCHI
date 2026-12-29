using System.Numerics;
using BOCCHI.Modules.Automator.Pots;
using static BOCCHI.Modules.Automator.Pots.PotTreasureFilter;
using D = BOCCHI.Modules.Automator.Pots.PotHintDirection;
using R = BOCCHI.Modules.Automator.Pots.PotHintDistance;

static class PotSouth1977Checks
{
    public static void Run(Action<bool, string> assert)
    {
        int count = 0;
        void Check(bool ok, string label)
        {
            assert(ok, $"South 1977: {label}");
            count++;
        }

        foreach (uint zone in new uint[] { 1252, 1346, 0 })
        foreach (uint fate in new uint[] { 1977, 1976, 2072, 2073 })
        foreach (bool bonus in new[] { false, true })
        foreach (bool opened in new[] { false, true })
            Check(PotSouth1977.Applies(zone, fate, bonus, opened) ==
                (zone == 1252 && fate == 1977 && !bonus && !opened), "scope");

        var pads = PotZoneData.GetPrimaryPads(1977).ToList();
        Vector3 Pad(float x) => pads.Single(p => p.X == x);
        var left = TimeSpan.FromSeconds(317);
        // Recorded bearings and skips. Positions at the precise time of a path
        // failure were not logged, so vary those origins independently.
        Vector3 start = new(-479.50284f, 75, 525.6902f);
        Vector3 south = new(-829.4464f, 62.612118f, 68.25828f);
        Vector3 slope = new(-835.39716f, 107, 596.4156f);
        Vector3[] failed = [Pad(-713.6796f), Pad(-746.1318f), Pad(-836.1612f), Pad(-734.1434f), Pad(-603.3457f)];
        var free = pads.Except(failed).ToList();
        List<Vector3> Route(bool enabled, int seconds = 317, bool confirmed = true,
            bool sameApproach = false, bool spare = false, bool recovery = true)
        {
            var c = new PotCompass();
            c.Select(pads, [], start, D.SouthWest, R.BeyondFar, true, left, p => p, true, enabled);
            foreach (var p in failed)
                c.RememberBlocked(p, sameApproach && p == failed[0] ? slope : start);
            var first = c.Select(free, [], south, D.South, R.BeyondFar, true, left, p => p, true, enabled);
            Check(first.SequenceEqual([failed[3]]), "preserve first retry");
            c.RememberBlocked(first[0], south);
            var available = free.ToList();
            var fresh = slope + new Vector3(90, 0, 90);
            if (spare) available.Add(fresh);
            var result = c.Select(available, [], slope, D.SouthEast, R.Far, confirmed,
                TimeSpan.FromSeconds(seconds), p => p, recovery, enabled);
            if (spare) Check(result[0] == fresh, "fresh match wins");
            if (result.Contains(failed[0]))
            {
                Check(c.Recovered && enabled && recovery && confirmed && seconds > 45, "retry guards");
                var repeated = c.Select(free, [], slope, D.SouthEast, R.Far, true, left, p => p, true, true);
                var fourth = c.Select(free, [], slope + new Vector3(54, 0, 44), D.SouthEast, R.Far,
                    true, left, p => p, true, true);
                Check(!repeated.Intersect(failed).Any() && !fourth.Intersect(failed).Any(), "one extra attempt");
            }
            return result;
        }
        var previous = Route(false);
        var retry = Route(true);
        Check(previous.Count == 9 && previous.All(p => Distance2D(slope, p) > 800), "historical fallback");
        Check(retry.SequenceEqual([failed[0]]) && Math.Abs(Distance2D(slope, retry[0]) - 166.53f) < .1f,
            "corroborated local pad");
        Check(Route(true, 45).All(p => !failed.Contains(p)), "deadline");
        Check(Route(true, sameApproach: true).SequenceEqual(previous), "same blocked approach");
        Check(Route(true, confirmed: false).All(p => !failed.Contains(p)), "no confirmed reading");
        Check(Route(true, recovery: false).All(p => !failed.Contains(p)), "recovery disabled");
        Check(Route(true, spare: true).All(p => !failed.Contains(p)), "no displacement");
        var watch = new PotMtrPadWatch();
        watch.Remember(retry[0], start);
        Check(!watch.SameApproach(retry[0], slope), "new approach passes MTR guard");
        watch.Remember(retry[0], Vector3.Lerp(slope, retry[0], .5f));
        Check(watch.SameApproach(retry[0], slope), "same corridor still blocked by MTR");
        var normal = new PotCompass();
        var east = normal.Select(pads, [], new(-479.0091f, 75, 527.2506f), D.East, R.BeyondFar,
            true, left, p => p, true, true);
        var se = normal.Select(pads, east, new(16.109901f, 65.93006f, 674.84973f), D.SouthEast,
            R.Close, true, left, p => p, true, true);
        Check(east[0] == Pad(17.60418f) && se[0] == Pad(67.45271f), "successful normal route");

        var compass = new PotCompass();
        var next = compass.Select(pads, [], new(-478.36557f, 75, 525.9012f), D.NorthEast,
            R.BeyondFar, true, left, p => p, true, true);
        next = compass.Select(pads, next, new(105.89826f, 105.572716f, 147.70592f), D.North,
            R.BeyondFar, true, left, p => p, true, true);
        next = compass.Select(pads, next, new(45.50727f, 111.36452f, -223.723f), D.NorthEast,
            R.Close, true, left, p => p, true, true);
        Check(compass.LocalProbe && !compass.HasCloseProbe, "one short probe is insufficient");
        next = compass.Select(pads, next, new(58.404358f, 111.557594f, -236.62009f), D.East,
            R.Immediate, true, left, p => p, true, true);
        var probe = next.Single();
        Check(compass.HasCloseProbe && Math.Abs(probe.X - 64.40436f) < .01f, "local mesh probe");
        var all = pads.Concat(PotZoneData.GetRerollPads(1252)).ToList();
        var t = DateTimeOffset.UnixEpoch.AddHours(1);
        var own = new PotReveal(new(62.6854f, 111.57405f, -236.62009f), 1252, t);
        // Only the distance to the personal reveal was known. Synthetic direction,
        // ownership, identity and ordinary coffer below exercise both outcomes.
        var point = own.Origin + Vector3.UnitX * 7.4f;
        Vector3[] ordinary = [new(55.31f, 111, -289.08f)];
        Check(ClassifyPad(point, all, ordinary) == PotPadMatch.OffPad, "unlisted candidate");
        var later = t.AddMilliseconds(400);
        PotSouth1977 Spawn()
        {
            var state = new PotSouth1977(probe);
            state.Sent(t.AddSeconds(-1));
            state.Observe(123, t);
            return state;
        }
        bool Take(PotSouth1977 state, uint owner = 0, Vector3? where = null,
            Vector3[]? ordinarySpots = null, DateTimeOffset? now = null, PotCompass? hints = null) =>
            state.TryLock(own, now ?? later, hints ?? compass, 123, where ?? point, owner,
                456, all, ordinarySpots ?? ordinary);
        var wait = new PotHuntRecovery();
        var live = Spawn();
        Check(wait.Observe(own, 1252, t.AddMinutes(-1), t) && wait.Waiting(later) &&
            !wait.Observe(own, 1252, t.AddMinutes(-1), later), "personal reveal starts once");
        Check(!live.CanInspect(null, t) && !new PotSouth1977(probe).CanInspect(own, t), "own reveal and use");
        Check(!live.CanInspect(own with { Territory = 1346 }, t) &&
            !live.CanInspect(own with { At = t.AddSeconds(-2) }, t) &&
            !live.CanInspect(own with { Origin = point }, t), "wrong island, stale or unrelated reveal");
        Check(!Take(live, now: t.AddMilliseconds(349)) && Take(live) && !Take(live), "stable single acquisition");
        Check(live.Holds(123, 123) && !live.Holds(124, 123) && !live.Holds(123, null) &&
            !live.CanInspect(own, t.AddSeconds(9)), "track only active ID during interaction");
        Check(Take(Spawn(), 456) && Take(Spawn(), 0xE0000000) && !Take(Spawn(), 999), "ownership");
        Check(!Take(Spawn(), where: point + Vector3.UnitY * 6) && !Take(Spawn(), where: point + Vector3.UnitX * 3)
            && !Take(Spawn(), where: own.Origin - Vector3.UnitX * 7.4f)
            && !Take(Spawn(), where: new Vector3(float.NaN)), "level, range, bearing and invalid position");
        Check(!Take(Spawn(), ordinarySpots: []) && !Take(Spawn(), ordinarySpots: [point]), "ordinary coffer veto");
        Check(!Take(Spawn(), hints: normal) && !Take(Spawn(), now: t.AddSeconds(6)), "hint and expiry");
        var old = new PotSouth1977(probe);
        old.Before(123);
        old.Sent(t.AddSeconds(-1));
        Check(!old.Observe(123, t) && !Take(old), "previous object");
        var two = Spawn();
        Check(!two.Observe(124, later) && !Take(two) && !two.Observe(123, later), "ambiguity persists");
        var reset = new PotSouth1977(probe);
        reset.Sent(t.AddSeconds(-6));
        reset.Before(123);
        reset.Sent(t.AddSeconds(-1));
        Check(!reset.Observe(123, t) && !Take(reset), "preserve previous IDs on retry");
        var missing = Spawn();
        missing.Missing();
        missing.Observe(123, later);
        Check(!Take(missing) && Take(missing, now: t.AddSeconds(1)), "visibility gap");
        var delayed = new PotSouth1977(probe);
        delayed.Sent(t.AddSeconds(-6));
        Check(!delayed.CanInspect(own, t), "late message");
        delayed.Sent(t.AddSeconds(-1));
        delayed.Before(123);
        delayed.Observe(123, t);
        Check(Take(delayed), "fresh retry; object spawned before log message");
        Console.WriteLine($"South 1977: {count} checks; {previous.Count} far candidates -> {Distance2D(slope,retry[0]):F1}y; local reveal guards passed.");
    }
}
