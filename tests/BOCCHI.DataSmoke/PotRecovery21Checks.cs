using BOCCHI.Data;
using BOCCHI.Modules.Automator.Pots;
using System.Numerics;

internal static class PotRecovery21Checks
{
    internal static void Run(Action<bool, string> check)
    {
        var corridor = PotPadMemory.Corridor;
        var ledge = PotPadMemory.Ledge;
        var pool = PotZoneData.GetPrimaryPads(2073).ToList();
        var t = DateTimeOffset.UnixEpoch;
        var longRange = PotHintDistance.BeyondFar;
        var ample = TimeSpan.FromMinutes(7);
        foreach (var fate in new uint[] { 1976, 1977, 2072, 2073, 1970 })
        foreach (var zone in new uint[] { ZoneData.NORTHHORN, ZoneData.SOUTHHORN, 0 })
        foreach (var bonus in new[] { true, false })
            check(PotPadMemory.North(zone, fate, bonus) ==
                (zone == ZoneData.NORTHHORN && fate == 2073 && !bonus), "North exception scope");

        // Recorded departure and blocked positions from four separate 2073 hunts.
        (Vector3 From, Vector3 Blocked)[] routes =
        [
            (new(-502.68088f,53.095837f,244.38878f), new(-175.67845f,4.347931f,-60.89837f)),
            (new(-510.90933f,53.158737f,246.23529f), new(-175.59344f,4.3542414f,-60.858444f)),
            (new(-510.9575f,53.14573f,243.97858f), new(-175.51796f,4.359043f,-60.847637f)),
            (new(-506.10956f,53.112953f,241.80678f), new(-175.32108f,4.378586f,-60.60367f))
        ];
        foreach (var (from, blocked) in routes)
        {
            var options = new PotCompass().Select(pool, Array.Empty<Vector3>(), from, PotHintDirection.NorthEast,
                longRange, true, ample, _ => null);
            check(options.Count == 11 && options[0] == corridor, "Recorded initial compass rank");
            check(PotPadMemory.Recheck(corridor, blocked, from, 2, ample) &&
                !PotPadMemory.Recheck(corridor, blocked, from, 1, ample) &&
                !PotPadMemory.Recheck(ledge, blocked, from, 2, ample) &&
                !PotPadMemory.Recheck(corridor, blocked, blocked, 2, ample) &&
                !PotPadMemory.Recheck(corridor, corridor, from, 2, ample) &&
                !PotPadMemory.Recheck(corridor, blocked, from, 2, TimeSpan.FromSeconds(40)), "One useful distant reading");
            var memory = new PotPadMemory();
            var original = options.ToArray();
            memory.Fail(2073, corridor, t);
            memory.Fail(2073, ledge, t);
            check(!memory.PreferAlternative(2072, options, from, longRange, t) &&
                !memory.PreferAlternative(2073, options, from, PotHintDistance.Close, t) &&
                !memory.PreferAlternative(2073, options, from, PotHintDistance.Immediate, t) &&
                !memory.PreferAlternative(2073, [corridor], from, longRange, t) &&
                !memory.PreferAlternative(2073, [corridor, ledge], from, longRange, t) &&
                options.SequenceEqual(original), "Strong hints, other FATEs and last resorts never suppressed");
            check(memory.PreferAlternative(2073, options, from, longRange, t.AddMinutes(62)) &&
                options[0] != corridor && options[0] != ledge && options.Count == original.Length &&
                options.Skip(1).SequenceEqual(original.Where(p => p != options[0])), "Prioritize alternative without loss");
            Console.WriteLine($"Pot replay {from}: {original.Length} choices; changed {corridor} to {options[0]}.");
            memory.Reached(2073, corridor);
            check(!memory.Recent(2073, corridor, t) && memory.Recent(2073, ledge, t.AddMinutes(89)) &&
                !memory.Recent(2073, ledge, t.AddMinutes(90)), "Arrival clears one pad and remaining entry expires");
            memory.Fail(2073, blocked, t);
            check(!memory.Recent(2073, blocked, t), "No unbounded live position cache");
        }

        var probe = new PotPadRoute();
        int scans = 0;
        Vector3? Miss(int _) { scans++; return null; }
        check(probe.Resolve(ledge, 0, _ => null, out _, Miss) == PadResult.Wait, "Center miss");
        for (var ms = 1; ms <= 1000; ms++)
            check(probe.Resolve(ledge, ms, _ => ms == 1000 ? null : throw new Exception(), out _, Miss)
                  == (ms < 1000 ? PadResult.Wait : PadResult.Skip), "Bounded staggered probes");
        check(scans == 4, "Only four offset probes in 1000 ticks");
        probe.Reset();
        check(probe.Resolve(ledge, 0, _ => null, out _, Miss) == PadResult.Wait, "Deferred mesh");
        for (int i = 1; i <= 4; i++)
            check(probe.Resolve(ledge, 200 * i, _ => throw new Exception(), out _, Miss) == PadResult.Wait, "Offsets only");
        check(probe.Resolve(ledge, 1000, point => point, out var center, Miss) == PadResult.Ready &&
            center == ledge && scans == 8, "Retry original center after delayed mesh load");
        probe.Reset();
        var ground = ledge with { X = ledge.X + 1.25f, Y = 6.25f };
        Vector3? Edge(int i) => PotPadRoute.LedgeProbe(ledge, i, (_,_,_) => ground, _ => ground);
        check(probe.Resolve(ledge, 0, _ => null, out _, Edge) == PadResult.Wait &&
            probe.Resolve(ledge, 250, _ => null, out var aim, Edge) == PadResult.Ready &&
            probe.Endpoint(aim) == ground && aim.X == ledge.X && aim.Y == ground.Y &&
            PotPadRoute.Arrived(ground, aim) && !PotPadRoute.Arrived(ledge, aim), "Verified projection and arrival");
        check(PotPadRoute.LedgeProbe(ledge, 0, (_,_,_) => null, _ => ground) == null &&
            PotPadRoute.LedgeProbe(ledge, 0, (_,_,_) => ground + Vector3.UnitY * 4, _ => ground) == null &&
            PotPadRoute.LedgeProbe(ledge, 0, (_,_,_) => ground, s => s.Y > 10 ? ground : null) == null &&
            PotPadRoute.LedgeProbe(corridor, 0, (_,_,_) => ground, _ => ground) == null, "Reject missing mesh, wrong floor and wrong seed");
        Console.WriteLine("Pot 21: four north routes, priority, expiry, isolation and bounded mesh recovery passed.");
    }
}
