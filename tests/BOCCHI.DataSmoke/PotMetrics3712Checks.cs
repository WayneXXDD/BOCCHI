using BOCCHI.Modules.Automator.Pots;
using System.Globalization;
using System.Numerics;

internal static class PotMetrics3712Checks
{
    public static void Run(Action<bool, string> check)
    {
        var t = new DateTimeOffset(new DateTime(2025, 1, 1, 10, 44, 15, DateTimeKind.Local));
        var origin = new Vector3(62.570858f, 111.574265f, -236.66731f);
        var pad = new Vector3(45, 111.56f, -225);
        var own = new PotReveal(origin, 1252, t);
        var seen = new PotRevealEvidence();
        seen.Observe(own, 1346, t, t);
        seen.Observe(own, 1252, t.AddSeconds(1), t.AddSeconds(1));
        seen.Observe(own, 1252, t.AddMinutes(-1), t.AddSeconds(-1));
        check(!seen.Pending && !seen.BeginPass(t), "Ignore notices outside this hunt");
        seen.Observe(own, 1252, t, t);
        check(seen.BeginPass(t) && seen.Seen == PotObjectEvidence.None && seen.Nearest == "--",
            "A reveal does not prove any object was seen");
        check(Math.Abs(PotTreasureFilter.Distance2D(origin, pad) - 21.09) < .02 &&
            own.Matches(pad, 1252, t), "10:44:15 origin and nearest known pad");
        seen.Candidate(origin, pad, PotObjectEvidence.Untargetable);
        seen.Observe(own, 1252, t, t.AddSeconds(1));
        seen.Mark(PotObjectEvidence.GenericNearby);
        check(seen.BeginPass(t.AddSeconds(29)) && !seen.BeginPass(t.AddSeconds(30.1)) && seen.Passes == 2 &&
            seen.Seen == (PotObjectEvidence.Untargetable | PotObjectEvidence.GenericNearby),
            "A disappearing object survives in the summary, duplicate notices do not extend the window");
        seen.Resolved();
        seen.BeginBonus(t.AddSeconds(32));
        seen.Observe(own, 1252, t, t.AddSeconds(33));
        check(!seen.Pending, "Bonus cannot reuse the first reveal");
        seen.Observe(own with { At = t.AddSeconds(34) }, 1252, t, t.AddSeconds(34));
        check(seen.Pending && seen.Bonus && seen.Passes == 0 && seen.Seen == PotObjectEvidence.None, "Independent bonus evidence");

        var cases = 0;
        foreach (var x in new[] { 0f, 1f, 21.99f, 22f, 22.01f, 28f, 28.01f, 60f })
        foreach (var ordinary in new[] { 0f, 1f, 21.99f, 22f, 23f, 70f })
        foreach (var level in new[] { -500f, 0f, 100f })
        {
            Vector3[] pads = [new(x, level, 0), new(300, 10, 0)];
            Vector3[] other = [new(ordinary, -500, 0)];
            var expected = x <= 22 && ordinary >= x;
            check(PotTreasureFilter.IsOnPotPad(Vector3.Zero, pads, other) == expected, "Pad acceptance changed");
            check(PotTreasureFilter.ClassifyPad(Vector3.Zero, pads, other) ==
                (x > 22 ? PotPadMatch.OffPad : ordinary < x ? PotPadMatch.OrdinaryCloser : PotPadMatch.Valid),
                "Wrong rejection reason");
            cases++;
        }
        // Use exact coordinates for the inclusive boundary. Adding 28 to the logged
        // non-integer X rounds the measured difference to 28.000004 in single precision.
        var boundary = own with { Origin = Vector3.Zero };
        check(!PotTreasureFilter.IsOnPotPad(origin, [], []) &&
            boundary.Matches(new Vector3(28, 0, 0), 1252, t) &&
            !boundary.Matches(new Vector3(MathF.BitIncrement(28), 0, 0), 1252, t) &&
            own.Matches(origin + new Vector3(27.99f, 0, 0), 1252, t) &&
            !own.Matches(origin + new Vector3(28.1f, 0, 0), 1252, t), "Keep identity radius");
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var day = t.LocalDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            File.WriteAllText(file, "{\"" + day + "\":{\"Opened\":17,\"Bonus\":2,\"Seconds\":3600,\"Failed\":4,\"NotJoined\":3}}");
            var stats = new PotJournal();
            stats.Load(file);
            stats.Tick(t, true);
            check(stats.Today is { Opened: 17, Bonus: 2, Failed: 4, NotJoined: 3, EarlyAttempts: 0,
                BonusAttempts: 0, WaitSamples: 0 } && stats.Rate == 17, "3.7.1.1 day must load without backfilling samples");
            stats.Sample(t, 1976, 0);
            check(stats.Today.WaitSamples == 0 && !stats.TakeEarly(1976), "Initial island is not a switch");
            stats.Rotation(t, true);
            stats.Sample(t.AddSeconds(59.5), 0, 1976);
            stats.Sample(t.AddSeconds(60), 1976, 0);
            stats.Sample(t.AddSeconds(61), 1976, 0);
            check(stats.TakeEarly(1976) && !stats.TakeEarly(1976), "Early arrival can be consumed only once");
            stats.Finish(t.AddMinutes(2), true, "first", early: true);
            stats.Finish(t.AddMinutes(3), true, "second", bonus: true, early: true);
            stats.Rotation(t.AddMinutes(4), false);
            stats.Sample(t.AddMinutes(7), 1977, 0);
            stats.Finish(t.AddMinutes(8), false, "no reward", noBuff: true);
            stats.Finish(t.AddMinutes(9), false, "reveal timeout", unopenedReveal: true);
            stats.BonusMiss(t.AddMinutes(10));
            stats.Sample(t.AddMinutes(11), 0, 1977);
            stats.Sample(t.AddMinutes(11).AddSeconds(1), 1977, 0);
            stats.RecordMiss(t.AddMinutes(12), true, 1977);
            stats.Sample(t.AddMinutes(13), 0, 1976);
            stats.Sample(t.AddMinutes(14), 1976, 0);
            check(!stats.TakeEarly(1976), "Stale stand sample");
            stats.Sample(t.AddMinutes(14), 0, 1976);
            stats.Sample(t.AddMinutes(14).AddSeconds(1), 1976, 0);
            stats.Sample(t.AddMinutes(14).AddSeconds(2), 0, 0);
            stats.Sample(t.AddMinutes(14).AddSeconds(31), 1976, 0);
            check(!stats.TakeEarly(1976), "Do not credit a later spawn after an interrupted encounter");
            stats.Rotation(t.AddMinutes(15), true);
            stats.Tick(t.AddMinutes(16), false);
            stats.Sample(t.AddMinutes(17), 1976, 0);
            stats.Flush();
            var reloaded = new PotJournal();
            reloaded.Load(file);
            reloaded.Tick(t.AddDays(1), false);
            check(reloaded.Yesterday is { Opened: 19, Bonus: 3, Failed: 6, NotJoined: 4, EarlyAttempts: 2, EarlyWins: 1,
                    NoBuff: 1, UnopenedReveal: 1, BonusAttempts: 2, BonusWins: 1, WaitSamples: 2, WaitSeconds: 240 } &&
                reloaded.Today is { Opened: 0, WaitSamples: 0 } && reloaded.Total == 19,
                "Keep receipts and new sample denominators independent across midnight, cancellation and reload");
        }
        finally { File.Delete(file); }
        Console.WriteLine($"Pot evidence and metrics: {cases} pad comparisons, 10:44 sample, rotation, legacy history, reload and midnight passed.");
    }
}
