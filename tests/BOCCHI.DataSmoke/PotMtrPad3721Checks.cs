using System.Numerics;
using BOCCHI.Modules.Automator.Pots;
using Result = BOCCHI.Modules.Automator.Pots.PotMtrPadWatch.Result;

internal static class PotMtrPad3721Checks
{
    internal static void Run(Action<bool, string> check)
    {
        var watch = new PotMtrPadWatch();
        var request = DateTimeOffset.UnixEpoch;
        Vector3 north = new(192.337f, -0.30f, 353.431f), primary = new(28.101f, 4, -16.699f);
        Vector3 bonusFrom = new(781.762f, 60.37f, -610.805f), bonus = new(-449.6f, 45.657f, -967);
        foreach (var (pad, origin) in new[] { (primary, north), (bonus, bonusFrom) })
        {
            watch.Pause();
            for (int ms = 0; ms <= 12000; ms += 500)
            {
                var position = origin + Vector3.UnitX * (ms % 1000 == 0 ? 0.3f : 0);
                var result = watch.Observe(pad, position, ms, request.AddSeconds(ms / 5000 * 5));
                check(result == (ms == 12000 ? Result.Stationary : Result.Continue),
                    $"MTR idle pad {pad} repeated paths at {ms}");
            }
        }

        for (int ms = 0; ms <= 30000; ms += 1000)
        {
            check(watch.Observe(primary, north, ms, request) == Result.Continue, "Single pending path");
        }
        check(watch.Observe(primary, north, 36000, request.AddSeconds(36)) == Result.Continue, "Skipped updates");
        watch.Pause();
        check(watch.Observe(primary, north, 37000, request.AddSeconds(37)) == Result.Continue, "Combat break");
        for (int ms = 38000; ms <= 68000; ms += 1000)
        {
            var pos = north - Vector3.UnitZ * ((ms - 37000) / 1000f);
            check(watch.Observe(primary, pos, ms, request.AddMilliseconds(ms)) == Result.Continue,
                "Repeated path requests while advancing");
        }

        // South 17:29-17:32. Interpolate the observed ledge, fall and return.
        Vector3 ledge = new(-645.3f, 126.1f, 6.7f), goal = new(-676.62f, 128.574f, 1.532f);
        Vector3[] stops = [ledge, new(-653.8f, 126, 2.2f), new(-654.5f, 115.2f, 4.1f),
            new(-650.9f, 86.9f, 17.2f), new(-628, 79, 107), new(-621, 84, 126), ledge];
        Result circuit = Result.Continue;
        long tick = 0;
        for (int lap = 1; lap <= 2; lap++)
        {
            for (int i = 1; i < stops.Length && circuit == Result.Continue; i++)
            for (int j = 1; j <= 14 && circuit == Result.Continue; j++)
            {
                tick += 500;
                var pos = Vector3.Lerp(stops[i - 1], stops[i], j / 14f);
                circuit = watch.Observe(goal, pos, tick, request.AddSeconds(lap));
            }
            check(circuit == (lap == 1 ? Result.Continue : Result.Loop), $"South wide loop {lap}");
        }

        watch.Pause();
        check(watch.Observe(goal, ledge, 0, request) == Result.Continue, "Start on upper ledge");
        for (int lap = 0; lap < 3; lap++)
        {
            var start = lap * 9000;
            check(watch.Observe(goal, stops[4], start + 3000, request) == Result.Continue &&
                watch.Observe(goal, stops[5], start + 6000, request) == Result.Continue &&
                watch.Observe(goal, ledge - 8 * Vector3.UnitY, start + 9000, request) == Result.Continue,
                "Lower floor is not a return to the same ledge");
        }
        Vector3 blocked = new(-603.3457f, 139, 858.6771f), from = new(-395.5f, 75, 675.1f);
        Vector3 westHint = new(16.169f, 65.923f, 674.672f);
        watch.Remember(blocked, from);
        check(watch.SameApproach(blocked, westHint) &&
            !watch.SameApproach(blocked, from - 80 * Vector3.UnitX) &&
            !watch.SameApproach(blocked, blocked - 500 * Vector3.UnitZ) &&
            !new PotMtrPadWatch().SameApproach(blocked, westHint),
            "South 17:25-17:27 retry only from a better approach, per hunt");

        var compass = new PotCompass();
        var left = TimeSpan.FromMinutes(3);
        var other = new Vector3(-275, 75, 675);
        compass.Select([blocked, other], [], from, PotHintDirection.SouthWest,
            PotHintDistance.BeyondFar, true, left, _ => null, true);
        compass.RememberBlocked(blocked, from);
        var retry = compass.Select([other], [other], westHint, PotHintDirection.West,
            PotHintDistance.BeyondFar, true, left, _ => null, true);
        check(compass.Recovered && retry.Count == 1 && retry[0] == blocked && watch.SameApproach(retry[0], westHint),
            "Original compass may reintroduce the failed pad from a more distant origin");
        var alternatives = compass.Select([other], [], westHint, PotHintDirection.West,
            PotHintDistance.BeyondFar, false, left, _ => null);
        check(alternatives.Count == 1 && alternatives[0] == other, "Retain a fresh candidate");
    }
}
