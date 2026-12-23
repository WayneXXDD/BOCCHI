using BOCCHI.Data;
using BOCCHI.Modules.Automator;
using BOCCHI.Modules.Automator.Pots;

internal static class PotIsland3711Checks
{
    public static void Run(Action<bool, string> check)
    {
        var start = DateTimeOffset.UnixEpoch;
        const uint north = ZoneData.NORTHHORN, south = ZoneData.SOUTHHORN;
        var n = new PotIsland(north, 2883584);
        var s = new PotIsland(south, 3080193);
        var cfg = new AutomatorConfig { PotRotation = true, PotAlternate = true, PotRetries = 3, PotWait = 10 };
        var islands = new PotIslands();
        var tracker = new PotCycleTracker();

        void Bind(PotIsland id, DateTimeOffset now)
        {
            check(!islands.Bind(tracker, id, now.AddMilliseconds(-500)) && islands.Bind(tracker, id, now),
                "Accept an island only after a stable identity");
        }

        void Observe(PotIsland id, DateTimeOffset now)
        {
            check(islands.Current == id, "Observe the correct pot island");
            var fate = id.Territory == north ? 2072u : 1976u;
            islands.Observe(tracker.Update(id.Territory, fate, now, now), now);
            tracker.Update(id.Territory, 0, now, now);
        }

        void Arrive(PotIsland destination, DateTimeOffset at, bool smart = true)
        {
            var same = destination == islands.Current;
            islands.Leaving(at.AddSeconds(-25), smart);
            if (smart)
                check(islands.Arrived(at.AddSeconds(-24), cfg) == null, "Stale exit frame ignored");
            islands.TerritoryChanged(tracker, 1278);
            islands.TerritoryChanged(tracker, destination.Territory);
            Bind(destination, at);
            check(islands.Arrived(at, cfg) == same && islands.Arrived(at, cfg) == null, "Exactly one arrival");
        }

        // Dec 23: 08:31 North returned to the same instance. South was already
        // known, so a timer on its own must not initiate another crossing.
        Bind(s, start);
        Observe(s, start);
        islands.Unbind(tracker);
        Bind(n, start.AddSeconds(1));
        Observe(n, start.AddSeconds(1));
        islands.Opened(start.AddMinutes(2));
        check(islands.Target(start.AddMinutes(2).AddSeconds(4), cfg, false) == north, "First North probe");
        var repeated = start.AddMinutes(3);
        Arrive(n, repeated);
        check(islands.Target(repeated.AddSeconds(9), cfg, false) == 0 &&
              islands.Target(repeated.AddSeconds(11), cfg, false) == south, "Same island retry delay");
        Arrive(s, repeated.AddSeconds(39));
        check(!islands.Ready && islands.Target(repeated.AddSeconds(60), cfg, false) == 0,
            "Do not bounce from a known South island back to North");

        // North also had a long timer on return at 08:42. Wait for a new hunt,
        // rather than immediately sending another North entry request.
        islands.Opened(start.AddMinutes(12));
        check(islands.Target(start.AddMinutes(12).AddSeconds(4), cfg, false) == north, "South to North");
        Arrive(n, start.AddMinutes(13));
        check(!islands.Ready && islands.Target(start.AddMinutes(14), cfg, false) == 0,
            "No second probe after a successful cross-zone arrival");
        var next = start.AddMinutes(28);
        Observe(n, next);
        islands.Opened(next.AddMinutes(2));
        var decision = next.AddMinutes(2).AddSeconds(4);
        check(islands.Target(decision, cfg, false) == south && islands.Target(decision, cfg, false) == south,
            "Use the recent duplicate to skip a redundant probe; dispatch recheck stays deterministic");
        cfg.PotAlternate = false;
        check(islands.Target(decision, cfg, false) == north, "Never cross if alternation is disabled");
        cfg.PotAlternate = true;
        cfg.PotRetries = 1;
        check(islands.Target(decision, cfg, false) == north, "One North attempt cannot silently become South");
        cfg.PotRetries = 3;
        check(islands.Target(decision, cfg, true) == 0 && !islands.Ready, "Live FATE preempts even a cached route");
        islands.Opened(next.AddMinutes(20));
        check(islands.Target(next.AddMinutes(20).AddSeconds(4), cfg, false) == 0, "Stay for imminent spawn");
        islands.Unbind(tracker);
        var other = new PotIsland(north, 3014657);
        Bind(other, next.AddMinutes(21));
        Observe(other, next.AddMinutes(21));
        islands.Opened(next.AddMinutes(22));
        check(islands.Target(next.AddMinutes(22).AddSeconds(4), cfg, false) == north,
            "Another server in the same territory has no duplicate evidence");

        islands.Unbind(tracker);
        Bind(n, start.AddMinutes(60));
        Observe(n, start.AddMinutes(60));
        islands.Opened(repeated.AddMinutes(60).AddSeconds(-10));
        check(islands.Target(repeated.AddMinutes(60).AddSeconds(-1), cfg, false) == south &&
              islands.Target(repeated.AddMinutes(60), cfg, false) == north, "Probe again after two pot cycles");
        Arrive(n, start.AddMinutes(64));
        cfg.PotRetries = 1;
        check(islands.Target(start.AddMinutes(65), cfg, false) == 0, "Reduced retry cap applies before departure");
        cfg.PotRetries = 3;
        islands.Cancel();
        islands.Opened(start.AddMinutes(66));
        check(islands.Target(start.AddMinutes(66).AddSeconds(5), cfg, false) == north,
            "Manual stop discards adaptive state");
        Arrive(n, start.AddMinutes(67), smart: false);
        islands.Opened(start.AddMinutes(68));
        check(islands.Target(start.AddMinutes(68).AddSeconds(5), cfg, false) == north,
            "Ordinary rotation cannot train smart pot decisions");
        Arrive(new PotIsland(south, n.Server), start.AddMinutes(69));
        check(!islands.Ready, "Same server ID in another territory is a different island");
        Console.WriteLine("Magic pot rotation: duplicate memory, actual crossings, controls, timers and resets passed.");
    }
}
