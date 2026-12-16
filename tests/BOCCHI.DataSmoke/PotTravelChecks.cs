using BOCCHI.Modules.Automator.Pots;
using System.Numerics;

static class PotTravelChecks
{
    public static void Run()
    {
        var checks = 0;
        void Check(bool result)
        {
            if (!result) throw new InvalidOperationException($"Pot travel failed at {checks}");
            checks++;
        }

        foreach (var delay in new[] { 125, 750, 1550, 13306 })
        {
            var mount = new PotDefenseMount();
            int requests = 0;
            for (int ms = 0; ms < delay; ms += 10)
            {
                if (mount.Request(true, ms)) requests++;
                Check(!PotRecovery.RequestRotation(true, false, false, true, true));
            }
            Check(requests == (delay + 749) / 750);
            Check(!mount.Request(false, delay));
            Check(PotRecovery.RequestRotation(true, false, true, true, true));
            Check(!PotRecovery.RequestRotation(true, false, true, false, true));
            Check(mount.Request(true, delay + 1));
        }

        Vector3 goal = new(100, 0, 0);
        var travel = new PotTravel(Vector3.Zero, goal, 0);
        long[] submitted = [0, 6735, 7988, 9900, 11158, 12411, 13674, 14909, 16162, 17412, 18661];
        var hits = 0;
        foreach (long ms in submitted)
        {
            travel.Replanned();
            if (travel.Circling(new(0, 0, ms % 2 == 0 ? 3 : -3), ms)) hits++;
        }
        Check(hits == 8);
        var idle = new PotTravel(Vector3.Zero, goal, 0);
        for (int n = 0; n < 3; n++) idle.Replanned();
        Check(!idle.Circling(Vector3.Zero, 5499));
        Check(idle.Circling(Vector3.Zero, 5500));
        foreach (var step in new[] { new Vector3(2,0,0), new Vector3(0,0,2), new Vector3(-2,0,0) })
        {
            var normal = new PotTravel(Vector3.Zero, goal, 0);
            for (int i = 0; i < 32; i++)
            {
                normal.Replanned();
                Check(!normal.Circling(step * i, i * 1250));
            }
        }

        Check(PotTravel.Equivalent([goal, Vector3.Zero], [goal, new(0.4f, 0, 0)]));
        Check(!PotTravel.Equivalent([goal], [goal, goal]));
        Check(!PotTravel.Equivalent([goal], [goal + Vector3.UnitY]));
        Check(!PotTravel.Equivalent([], []));
        var budget = new PotDetourBudget();
        var now = DateTimeOffset.UnixEpoch;
        for (int n = 0; n < 10; n++)
            Check(!budget.Exhausted(goal, now.AddSeconds(3*n), 100 - n * 3));
        Check(!budget.Exhausted(goal, now.AddSeconds(30), 73));
        Check(budget.Exhausted(goal, now.AddSeconds(33), 73));
        var pass = new PotPassage();
        Check(pass.Begin(goal, now));
        Check(pass.Active(goal, now.AddMilliseconds(14999)));
        Check(!pass.Active(goal, now.AddSeconds(15)));
        Check(!pass.Begin(goal, now.AddSeconds(16)));
        Check(!pass.Active(Vector3.Zero, now.AddSeconds(17)));
        Check(pass.Begin(Vector3.Zero, now.AddSeconds(18)));
        Check(!new PotPassage().Active(Vector3.Zero, now.AddSeconds(19)));
        Console.WriteLine($"Pot travel: {checks} checks passed");
    }
}
