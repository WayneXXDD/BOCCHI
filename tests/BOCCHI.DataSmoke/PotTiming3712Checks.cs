using BOCCHI.Data;
using BOCCHI.Modules.Automator;
using BOCCHI.Modules.Automator.Pots;

internal static class PotTiming3712Checks
{
    internal static void Run(Action<bool, string> check)
    {
        var start = new DateTimeOffset(2025, 1, 1, 10, 18, 19, TimeSpan.FromHours(8));
        var north = new PotIsland(ZoneData.NORTHHORN, 101);
        var south = new PotIsland(ZoneData.SOUTHHORN, 202);
        var cfg = new AutomatorConfig { PotRotation = true, PotAlternate = true, PotWait = 10, PotRetries = 3 };
        var islands = new PotIslands();
        var tracker = new PotCycleTracker();

        // A new ordinary FATE or CE after the initial wait must release Full
        // mode quickly. The wait chain and automator share this bounded check.
        var calls = 0;
        bool Alternative(bool available) { calls++; return available; }
        check(!islands.WaitGate.ShouldYield(false, 10, Alternative) &&
              !islands.WaitGate.ShouldYield(true, 509, Alternative) &&
              islands.WaitGate.ShouldYield(true, 510, Alternative) && calls == 2,
            "Event appearing during idle preposition interrupts within half a second");
        islands.Unbind(tracker);
        check(!islands.WaitGate.ShouldYield(false, 511, Alternative) && calls == 3,
            "No stale wait suppression carried to another island");
        var choices = new AutomatorConfig();
        void CompareFates()
        {
            foreach (var (id, enabled) in choices.FatesMap)
                check(PotWaitGate.WantsFate(choices, id, 45) == (enabled && !PotZoneData.IsPotFate(id)),
                    $"Full wait respects non-pot FATE switch {id}");
        }
        CompareFates();
        foreach (var setting in typeof(AutomatorConfig).GetProperties())
        {
            if (!setting.CanWrite || setting.PropertyType != typeof(bool) ||
                !setting.Name.StartsWith("Do", StringComparison.Ordinal) || setting.GetValue(choices) is not true)
                continue;
            setting.SetValue(choices, false);
            CompareFates();
            setting.SetValue(choices, true);
        }
        choices.MaxFateProgressPercent = 80;
        check(PotWaitGate.WantsFate(choices, 2074, 79) && !PotWaitGate.WantsFate(choices, 2074, 80) &&
              !PotWaitGate.WantsFate(choices, 9999, 0), "Progress cutoff and unknown IDs");
        choices.MaxFateProgressPercent = 0;
        check(!PotWaitGate.WantsFate(choices, 1962, 100), "Expired FATE cannot take over an idle estimate");

        void Bind(PotIsland id, DateTimeOffset at, bool smart = true)
        {
            islands.Unbind(tracker);
            check(!islands.Bind(tracker, id, at.AddMilliseconds(-500), smart)
                  && islands.WaitEstimate(id, at, 3) == null && islands.Bind(tracker, id, at, smart),
                "No forecast on transient island ID");
        }

        void Live(PotIsland id, uint fate, DateTimeOffset at)
        {
            check(id == islands.Current, "Actual spawn belongs to bound island");
            islands.Observe(tracker.Update(id.Territory, fate, at, at), at);
            tracker.Update(id.Territory, 0, at, at);
        }

        Bind(north, start);
        Live(north, 2072, start);
        // 10:18:19 -> return 11:22:49 -> 11:48:32. Old code had no timer.
        var back = start.AddMinutes(64).AddSeconds(30);
        var next = start.AddMinutes(90);
        var lead = next.AddMinutes(-3);
        Bind(north, back);
        var hint = islands.WaitEstimate(north, lead, 3);
        check(hint is { PredictedNextPotFateId: 2073, CurrentActivePotFateId: 0 } &&
              hint.PredictedNextSpawnAt == next && hint.AnchorSpawnAt == start &&
              !tracker.Get(north.Territory).HasKnownAnchor &&
              PotTimingPolicy.AllowsStart(tracker.Get(north.Territory), lead, TimeSpan.FromMinutes(10), true),
            "Three-slot return allows idle positioning but cannot suppress ordinary work");
        check(islands.WaitEstimate(north, lead.AddTicks(-1), 15) == null &&
              islands.WaitEstimate(north, lead, 2) == null &&
              islands.WaitEstimate(north with { Server = 0 }, lead, 3) == null &&
              islands.WaitEstimate(north with { Server = north.Server + 1 }, lead, 3) == null &&
              islands.WaitEstimate(south with { Server = north.Server }, lead, 3) == null,
            "Shorter configured lead respected; three-minute maximum and exact identity");
        islands.Opened(lead);
        check(islands.Target(lead.AddSeconds(4), cfg, false) == 0 && !islands.Ready,
            "Re-entry hint cannot cause a departure");
        var live = next.AddSeconds(13);
        check(islands.WaitEstimate(north, live, 3) == hint, "Tolerate thirteen seconds of slip");
        Live(north, 2073, live);
        check(islands.WaitEstimate(north, live, 3) == null &&
              tracker.Get(north.Territory).PredictedNextSpawnAt == live.AddMinutes(30),
            "Observed event immediately replaces forecast at actual spawn time");

        Bind(south, live);
        Live(south, 1977, live);
        var due = live.AddMinutes(60);
        Bind(south, due.AddMinutes(-1), smart: false);
        check(islands.WaitEstimate(south, due, 3) == null, "Statistics only");
        Bind(south, due.AddMinutes(-1));
        var timeout = due.AddSeconds(90);
        check(islands.WaitEstimate(south, timeout, 3)?.PredictedNextPotFateId == 1977 &&
              islands.WaitEstimate(south, timeout.AddTicks(1), 3) == null, "Even slot, finite wait");
        islands.Observe(tracker.Update(south.Territory, 0, timeout, timeout.AddSeconds(1)), timeout.AddSeconds(1));
        Bind(south, due.AddMinutes(29));
        check(islands.WaitEstimate(south, due.AddMinutes(30), 3) == null, "Miss invalidates history across visits");
        Bind(north, live.AddMinutes(91));
        var second = live.AddMinutes(120);
        check(islands.WaitEstimate(north, live.AddMinutes(91), 3)?.PredictedNextPotFateId == 2072 &&
              islands.WaitEstimate(north, second, 3) == null,
            "Return inside the previous slot's grace period never chains to the next slot");
        // Test an independent return after that window has expired.
        Bind(north, live.AddMinutes(92));
        check(islands.WaitEstimate(north, second, 3)?.PredictedNextPotFateId == 2073 &&
              islands.WaitEstimate(north, second.AddTicks(1), 3) == null, "Last permitted slot and hard age cap");
        tracker.TryApplyRemoteAnchor(north.Territory, 2072, second.AddMinutes(-10), second);
        islands.Observe(tracker.Get(north.Territory), second);
        check(islands.WaitEstimate(north, second, 3) == null, "Crowd report cancels stale slot");
        Bind(south, second);
        Live(south, 1976, second);
        Bind(south, second.AddHours(10));
        check(islands.WaitEstimate(south, second.AddHours(10), 3) == null, "No ten-hour ID reuse");

        // 12:48:40 -> return 13:50:37 -> 14:18:53. A different anchor and phase.
        islands = new PotIslands();
        tracker = new PotCycleTracker();
        var afternoon = start.AddMinutes(150).AddSeconds(21);
        Bind(north, afternoon);
        Live(north, 2073, afternoon);
        Bind(north, afternoon.AddMinutes(61).AddSeconds(57));
        var expected = afternoon.AddMinutes(90);
        check(islands.WaitEstimate(north, expected.AddMinutes(-3), 3)?.PredictedNextPotFateId == 2072 &&
              islands.WaitEstimate(north, expected.AddSeconds(13), 3)?.PredictedNextSpawnAt == expected,
            "Second observed re-entry, opposite pot");
        Live(north, 2073, expected.AddSeconds(13));
        check(islands.WaitEstimate(north, expected.AddSeconds(13), 3) == null &&
              tracker.Get(north.Territory).PredictedNextPotFateId == 2072,
            "Unexpected live phase takes priority");

        uint Cross(int? northOffset, int? alternative = null, int? measuredSeconds = null)
        {
            islands = new PotIslands();
            tracker = new PotCycleTracker();
            var decision = start.AddMinutes(40);
            var here = decision.AddMinutes(-12);
            // North offsets are seconds relative to departure. South's next spawn is 18m away.
            var sawSouthFirst = northOffset > 18 * 60;
            if (sawSouthFirst)
            {
                Bind(south, here);
                Live(south, 1977, here);
            }
            if (northOffset.HasValue)
            {
                var at = decision.AddMinutes(-30).AddSeconds(northOffset.Value);
                Bind(north, at);
                Live(north, 2072, at);
            }
            if (alternative.HasValue)
            {
                var other = north with { Server = north.Server + 1 };
                var at = decision.AddMinutes(-30).AddSeconds(alternative.Value);
                Bind(other, at);
                Live(other, 2073, at);
            }
            if (measuredSeconds.HasValue)
            {
                islands.Leaving(here.AddSeconds(-measuredSeconds.Value), true);
                islands.TerritoryChanged(tracker, 1278);
                islands.TerritoryChanged(tracker, south.Territory);
                Bind(south, here);
                check(islands.Arrived(here, cfg) == false, "Verified crossing");
            }
            else Bind(south, sawSouthFirst ? decision.AddMinutes(-1) : here);
            if (!sawSouthFirst) Live(south, 1977, here);
            islands.Opened(decision.AddSeconds(-4));
            var target = islands.Target(decision, cfg, false);
            check(target == islands.Target(decision, cfg, false), "Decision stable at dispatch");
            return target;
        }

        check(Cross(null) == north.Territory && Cross(-420) == north.Territory &&
              Cross(6 * 60) == north.Territory, "Unknown, expired and reachable: keep normal policy");
        check(Cross(74) == 0 && Cross(75) == north.Territory &&
              Cross(90, measuredSeconds: 80) == 0 && Cross(90, measuredSeconds: 25) == north.Territory,
            "Travel cost includes crossing and final approach");
        check(Cross(20 * 60) == 0 && Cross(60, 9 * 60) == north.Territory,
            "Veto much longer wait, retain viable alternative without assuming a specific server");
        Console.WriteLine("Pot timing: identity, real return times, forecast isolation, expiry and crossing costs passed.");
    }
}
