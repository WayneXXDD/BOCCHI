using System.Numerics;
using BOCCHI.Data;
using BOCCHI.Enums;
using BOCCHI.Modules.Automator;
using BOCCHI.Modules.Automator.Pots;

internal static class PotRecovery20Checks
{
    public static void Run(Action<bool, string> check)
    {
        var t = DateTimeOffset.UnixEpoch;
        const uint south = ZoneData.SOUTHHORN;
        foreach (var smart in new[] { false, true })
        foreach (var buff in new[] { false, true })
        {
            check(PotHuntPolicy.EvaluateRotation(smart, true, false, buff) == smart, "Existing win gate");
            check(!PotHuntPolicy.EvaluateRotation(smart, false, false, buff), "No rotation after unrelated stop");
            check(PotHuntPolicy.EvaluateRotation(smart, false, true, buff) == (smart && !buff), "No reward gate");
            check(PotHuntPolicy.ProtectFromReturn(smart, buff) == (smart && buff), "Pot return scope");
        }
        var islands = new PotIslands();
        var tracker = new PotCycleTracker();
        var cfg = new AutomatorConfig { PotRotation = true, PotAlternate = true, PotWait = 10, PotSpawnLeadMinutes = 3 };
        var id = new PotIsland(south, 17);
        islands.Bind(tracker, id, t);
        islands.Bind(tracker, id, t.AddSeconds(1));
        tracker.Update(south, 1977, t, t);
        islands.Observe(tracker.Get(south), t);
        tracker.Update(south, 0, t, t.AddMinutes(1));
        var end = t.AddMinutes(2);
        if (PotHuntPolicy.EvaluateRotation(true, false, true, false)) islands.Opened(end);
        check(islands.Target(end, cfg, false) == 0 &&
            islands.Target(end.AddSeconds(4), cfg, false) == ZoneData.NORTHHORN, "Re-evaluate long wait after missing reward");
        check(islands.Target(end.AddSeconds(5), cfg, true) == 0 && !islands.Ready, "Live pot cancels rotation");
        islands.Opened(t.AddMinutes(26));
        check(islands.Target(t.AddMinutes(26).AddSeconds(5), cfg, false) == 0, "Stay for imminent spawn");

        var dest = Aethernet.Eldergrowth.GetData().Destination;
        var other = new PotIslands();
        other.Opened(end);
        check(!other.Ready, "Unknown island must not rotate");
        var previous = Path.GetTempFileName();
        try
        {
            var key = t.LocalDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            File.WriteAllText(previous, "{\"" + key + "\":{\"Opened\":32,\"Bonus\":2,\"Failed\":7}}");
            var journal = new PotJournal();
            journal.Load(previous);
            journal.Tick(t, false);
            check(!journal.Error && journal.Today is { Opened: 32, Bonus: 2, Failed: 7, Missed: 0, NotJoined: 0 },
                "Pre-upgrade journal retained, no invented misses");
        }
        finally { File.Delete(previous); }
        foreach (var pos in new Vector3[] {
            new(301.6417f,103.0201f,305.17938f), new(302.4757f,102.99427f,305.8504f),
            new(302.7457f,103.02813f,304.97238f), new(302.6137f,102.987076f,306.0354f),
            new(301.7077f,103.0048f,305.57538f) })
        {
            check(Vector3.Distance(pos, dest) > AethernetData.DISTANCE, "Recorded fallback must fail old landing gate");
            foreach (var fate in new uint[] { 1976, 1977, 2072, 2073, 1965, 0 })
            foreach (var zone in new uint[] { south, ZoneData.NORTHHORN })
            foreach (var shard in new[] { Aethernet.Eldergrowth, Aethernet.BaseCamp })
            foreach (var enabled in new[] { true, false })
            foreach (var loaded in new[] { true, false })
                check(PotHuntPolicy.AllowLanding(enabled, fate, zone, shard, loaded, pos, dest)
                    == (enabled && loaded && zone == south && fate is 1976 or 1977 && shard == Aethernet.Eldergrowth),
                    "Wrong territory, shard, activity or transition");
        }
        foreach (var offset in new[] { Vector3.UnitY * 3, Vector3.UnitX * 6.01f, new Vector3(float.NaN) })
            check(!PotHuntPolicy.AllowLanding(true, 1976, south, Aethernet.Eldergrowth, true, dest + offset, dest), "Invalid landing");

        var attendance = new PotAttendance();
        uint Read(int seconds, uint live = 0, uint selected = 0, bool joined = false)
            => attendance.Observe(t.AddSeconds(seconds), live, selected, joined, out _);
        check(Read(0) == 0 && Read(1, 1976) == 0 && Read(2) == 0 && Read(5, 1976) == 0, "Prediction or brief gap");
        Read(8);
        check(attendance.Observe(t.AddSeconds(13), 0, 0, false, out var tried) == 1976 && !tried && Read(20) == 0, "Missed only once");
        attendance.Selected(2073);
        Read(25, 2073, 2073);
        Read(26);
        check(attendance.Observe(t.AddSeconds(32), 0, 0, false, out tried) == 2073 && tried, "17:05 ended before arrival");
        Read(40, 2072, 2072, true);
        Read(41);
        check(Read(48) == 0, "Participation without buff is not missed");
        Read(50, 1977);
        Read(51);
        attendance.Joined(1977);
        check(Read(57) == 0, "Late farm signal suppresses miss");
        Read(60, 1976);
        attendance.Reset();
        check(Read(62) == 0 && Read(72) == 0, "No missed count on stop or territory change");

        var origin = new Vector3(-673.12946f, 5, -759.5907f);
        var southPads = PotZoneData.GetRerollPads(south);
        var pads = new Queue<Vector3>(new[] { southPads[9], southPads[13], southPads[11] });
        var old = pads.ToHashSet();
        var detour = new PotBearingDetour();
        var time = TimeSpan.FromMinutes(5);
        check(!detour.Redirect(pads, origin, 2, time) && !detour.Redirect(pads, origin, 3, TimeSpan.FromSeconds(44)),
            "Keep existing retry and deadline");
        var pair = new Queue<Vector3>(new[] { southPads[9], southPads[13] });
        var pairChoice = new PotBearingDetour();
        check(pairChoice.Redirect(pair, origin, 3, time) && pair.Peek() == southPads[13] &&
            !pairChoice.Redirect(pair, origin, 3, time), "16:10 two directions separated by 22.86 degrees, no bounce");
        check(detour.Redirect(pads, origin, 3, time) && pads.Peek() == southPads[11] && pads.Last() == southPads[9],
            "16:10 third blocked retry chooses 204y at 20.08 degrees over 251y at 22.86 degrees");
        check(detour.Redirect(pads, origin, 3, time) && pads.Peek() == southPads[13] &&
            !detour.Redirect(pads, origin, 3, time) && pads.Count == old.Count && old.SetEquals(pads), "Bounded, no bounce, preserve pads");
        var same = new Queue<Vector3>(new[] { Vector3.UnitX * 20, Vector3.UnitX * 40, Vector3.UnitZ * 250 });
        check(!new PotBearingDetour().Redirect(same, Vector3.Zero, 3, time) && same.Count == 3, "No same corridor or huge diversion");
        Console.WriteLine("Pot recovery 20: rotation, return, 480 landing combinations, attendance and bonus detours passed.");
    }
}
