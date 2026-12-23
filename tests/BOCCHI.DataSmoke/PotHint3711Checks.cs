using System.Numerics;
using BOCCHI.Modules.Automator.Pots;
using static BOCCHI.Modules.Automator.Pots.PotTreasureFilter;
using D = BOCCHI.Modules.Automator.Pots.PotHintDirection;
using R = BOCCHI.Modules.Automator.Pots.PotHintDistance;

internal static class PotHint3711Checks
{
    private static readonly TimeSpan Ample = TimeSpan.FromMinutes(5);

    public static void Run()
    {
        static void Check(bool value, string label)
        {
            if (!value) throw new InvalidOperationException("Pot compass recovery: " + label);
        }

        // 12/23 readings. Positions are the following navmesh requests' origins,
        // not measurements of the actual coffer or proof of a successful route.
        var north = PotZoneData.GetPrimaryPads(2073).ToList();
        var blocked = north.Single(p => p.X == -113.4943f);
        // Seven pads had already been skipped, including both ledge positions.
        var afterSkip = north.Where(p => p.X is not (-113.4943f or -109.5452f or 93.4f or 47.6f
            or 190.3622f or -184f or -172.6f)).ToList();
        var from = new Vector3(-88.61097f, 2.4f, 3.446f);
        foreach (bool enabled in new[] { false, true })
        {
            var compass = new PotCompass();
            compass.Select(north, [], new(-506, 53, 242), D.NorthEast, R.BeyondFar, true, Ample, _ => null);
            compass.Select(north, [], new(-260, 3, 56), D.NorthEast, R.Far, true, Ample, _ => null);
            compass.RememberBlocked(blocked, new(-260, 3, 56));
            var result = compass.Select(afterSkip, [], from, D.North, R.Close, true, Ample,
                _ => throw new InvalidOperationException("known pad needs no projection"), enabled);
            Check(enabled ? result.SequenceEqual([blocked]) : Distance2D(from, result[0]) > 600,
                "09:58 Close and the blocked 2073 approach");
            if (!enabled) continue;
            compass.RememberBlocked(blocked, new(-260, 3, 56));
            Check(!compass.Select(afterSkip, [], from + Vector3.UnitX * -10, D.North, R.Close, true,
                Ample, _ => null, true).Contains(blocked), "no third attempt");
        }

        var east = PotZoneData.GetPrimaryPads(2072).ToList();
        var pad = east.Single(p => p.X == 948.5978f);
        var start = new Vector3(928, 74, -334);
        foreach (var mode in new[] { "recover", "same", "deadline", "unconfirmed", "mesh", "healthy" })
        {
            var compass = new PotCompass();
            compass.Select(east, [], new(235, 10, -483), D.East, R.BeyondFar, true, Ample, _ => null);
            compass.Select(east, [], new(810, 78, -278), D.NorthEast, R.BeyondFar, true, Ample, _ => null);
            compass.Select(east, [], new(913, 61, -462), D.North, R.Far, true, Ample, _ => null);
            if (mode != "mesh") compass.RememberBlocked(pad, mode == "same" ? start : new(907, 60, -510));
            var available = east.Where(p => p != pad).ToList();
            var healthy = pad + Vector3.UnitX * -3;
            if (mode == "healthy") available.Add(healthy);
            var next = compass.Select(available, [], start, D.North, R.BeyondFar, mode != "unconfirmed",
                mode == "deadline" ? TimeSpan.FromSeconds(45) : Ample, _ => null, true);
            Check(next.Contains(pad) == (mode == "recover"), "13:48 blocked 2072 approach " + mode);
            if (mode == "healthy") Check(next[0] == healthy, "healthy route takes priority");
        }

        var south = PotZoneData.GetPrimaryPads(1977).ToList();
        var southern = new PotCompass();
        var first = new Vector3(-481.68f, 75, 538.01f);
        var failed = southern.Select(south, [], first, D.SouthWest, R.BeyondFar, true, Ample, _ => null);
        failed.AddRange(south.Where(p => p.X is -836.7586f or -603.3457f));
        foreach (var point in failed) southern.RememberBlocked(point, first);
        var later = southern.Select(south.Except(failed).ToList(), [], new(-829, 62, 68), D.South,
            R.BeyondFar, true, Ample, _ => null, true);
        Check(later.Count == 1 && failed.Contains(later[0]), "14:42 southern compass from another side");

        var close = new Vector3(-171.09819f, 6.002f, 103.66772f);
        foreach (var offset in new[] { Vector3.Zero, Vector3.UnitY * 5, Vector3.UnitX * 3, new Vector3(float.NaN) })
        {
            var compass = new PotCompass();
            compass.Select(north, [], new(-503, 53, 249), D.East, R.BeyondFar, true, Ample, _ => null);
            compass.Select(north, [], new(193, 0, 354), D.NorthWest, R.BeyondFar, true, Ample, _ => null);
            var calls = 0;
            Vector3? Project(Vector3 p) { calls++; return p + offset; }
            var result = compass.Select(north, [], close, D.SouthWest, R.Close, true, Ample, Project, true);
            Check(compass.LocalProbe == (offset == Vector3.Zero), "17:23 local probe must be safe");
            if (compass.LocalProbe) Check(result.Count == 1 && Distance2D(result[0], close) <= 21, "bounded local probe");
            compass.Select(north, [], close + Vector3.UnitX * 5, D.SouthWest, R.Close, true, Ample, Project, true);
            Check(calls == 1, "one close projection per hunt");
        }

        var ranking = new PotCompass();
        Vector3 real = new(160, 0, 0), wrong = new(500, 0, 0), other = new(-20, 0, 0);
        List<Vector3> pool = [wrong, other, real];
        ranking.Select(pool, [], new(160, 0, 40), D.North, R.Close, true, Ample, _ => null);
        Check(ranking.PrioritizeFallback(pool).SequenceEqual(pool), "single reading preserves order");
        var choices = ranking.Select(pool, [wrong], Vector3.Zero, D.East, R.Far, true, Ample, _ => null, true);
        Check(choices.SequenceEqual([real]), "reopen when direction agrees but range contradicts");
        Check(ranking.PrioritizeFallback(pool).SequenceEqual([real, wrong, other]), "fallback retains all other pads");

        int solved = 0;
        foreach (var fate in PotZoneData.PotFates)
        {
            var authored = PotZoneData.GetPrimaryPads(fate.Id).ToList();
            foreach (var target in authored)
            {
                var compass = new PotCompass();
                var basis = authored;
                var location = fate.Center;
                for (int i = 0; i < 10 && Distance2D(location, target) > 2; i++)
                {
                    var distance = Distance2D(location, target);
                    var direction = (D)(1 + (int)((Bearing(location, target) + 22.5f) / 45f) % 8);
                    var band = distance <= 20 ? R.Immediate : distance <= 100 ? R.Close : distance <= 200 ? R.Far : R.BeyondFar;
                    basis = compass.Select(authored, basis, location, direction, band, true, Ample, v => v, true);
                    Check(basis.Count > 0 && !basis.Any(compass.Visited), "no repeat or empty choice");
                    location = basis[0];
                }
                Check(Distance2D(location, target) <= 2, "exact compass retained");
                solved++;
            }
        }
        Console.WriteLine($"Magic pot compass recovery: 4 recorded hint sequences, guard checks and {solved} exact destinations passed.");
    }
}
