using BOCCHI.Modules.Automator.Pots;
using System.Numerics;

static class PotApproachChecks
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool value, string reason)
        {
            checks++;
            if (!value) throw new InvalidOperationException(reason);
        }
        var start = DateTimeOffset.UnixEpoch;
        DateTimeOffset? missing = null;
        Check(PotApproach.WaitForTarget(false, start, ref missing), "first missing frame");
        Check(PotApproach.WaitForTarget(false, start.AddMilliseconds(990), ref missing), "delayed object");
        Check(!PotApproach.WaitForTarget(true, start.AddSeconds(1), ref missing) && missing == null, "reappeared");
        Check(PotApproach.WaitForTarget(false, start.AddSeconds(2), ref missing), "new disappearance");
        Check(!PotApproach.WaitForTarget(false, start.AddSeconds(3), ref missing), "sustained disappearance");
        foreach (var pot in PotZoneData.PotFates)
        {
            var other = pot.TerritoryId + 1;
            var mark = new PotReveal(pot.Center, pot.TerritoryId, start);
            Check(mark.Matches(pot.Center + new Vector3(28, -500, 0), pot.TerritoryId, start.AddSeconds(599)), "flat reveal");
            Check(!mark.Matches(pot.Center + Vector3.UnitZ * 29, pot.TerritoryId, start), "remote reveal");
            Check(!mark.Matches(pot.Center, other, start), "zone");
            Check(!mark.Matches(pot.Center, pot.TerritoryId, start.AddMinutes(10)), "stale");
            Check(!mark.Matches(pot.Center, pot.TerritoryId, start.AddSeconds(-1)), "clock");
            Check(PotApproach.CrossesOtherFate(2079, pot.Id, true), "pass through");
            Check(!PotApproach.CrossesOtherFate(pot.Id, pot.Id, true), "same fate");
            Check(!PotApproach.CrossesOtherFate(0, pot.Id, true), "outdoors");
            Check(!PotApproach.CrossesOtherFate(2079, pot.Id, false), "no escort");
            foreach (int hz in new[] { 10, 30, 60, 144 })
            {
                var route = new PotPathWatch();
                int retries = 0;
                bool exhausted = false;
                for (int i = 0; i < 20 * hz; i++)
                {
                    var decision = route.Observe(pot.Center, 10, start.AddSeconds((double)i / hz), false, false);
                    if (decision == PotPathDecision.Replan) retries++;
                    if (decision == PotPathDecision.Exhausted)
                    {
                        Check(i >= 18 * hz, "early timeout");
                        exhausted = true;
                        break;
                    }
                }
                Check(exhausted && retries == 2, "retry cap");
                route.WalkedIn = true;
                route.Observe(pot.Center + new Vector3(3,0,0), 9, start.AddSeconds(22), false, false);
                Check(route.Retries == 0 && !route.WalkedIn, "new pad");
                route.Reset();
                Check(route.Target == null, "reset");
                for (int i = 0; i < 25 * hz; i++)
                    Check(route.Observe(pot.Center, 40 - (float)i/hz, start.AddSeconds((double)i/hz), false, true)
                        == PotPathDecision.Continue, "progress");
                Check(route.Observe(pot.Center, 15, start.AddSeconds(60), true, false) == PotPathDecision.Continue, "casting");
            }
        }
        Check(PotApproach.CanOpen(2, false) && !PotApproach.CanOpen(2.1f, false), "normal reach");
        Check(PotApproach.CanOpen(3.5f, true) && !PotApproach.CanOpen(3.51f, true), "fallback reach");
        Check(PotApproach.CanWalkIn(4, 0, true, true), "walk in");
        Check(!PotApproach.CanWalkIn(5, 0, true, true) && !PotApproach.CanWalkIn(3, 2, true, true), "long or vertical");
        Check(!PotApproach.CanWalkIn(3, 0, false, true) && !PotApproach.CanWalkIn(3, 0, true, false), "active or first");
        Console.WriteLine($"Pot approach: {checks} checks passed across {PotZoneData.PotFates.Count} FATEs.");
    }
}
