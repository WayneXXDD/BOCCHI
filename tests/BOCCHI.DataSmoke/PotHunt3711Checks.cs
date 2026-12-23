using System.Numerics;
using BOCCHI.Data;
using BOCCHI.Modules.Automator.Pots;

internal static class PotHunt3711Checks
{
    public static void Run(Action<bool, string> check)
    {
        var t = DateTimeOffset.UnixEpoch;
        static TimeSpan Seconds(double n) => TimeSpan.FromSeconds(n);
        var player = Vector3.Zero;
        var forward = new Vector3(100, 0, 0);
        var parallel = new Vector3(110, 0, 5);
        var west = new Vector3(-210, 0, 0);
        var right = new Vector3(5, 0, 120);
        var near = new Vector3(2, 0, 1);
        var tooFar = new Vector3(0, 0, 251);
        Vector3[] initial = [forward, parallel, west, right, tooFar];
        var pads = new Queue<Vector3>(initial);
        var detour = new PotBearingDetour();
        check(!detour.Redirect(pads, player, 1, Seconds(120), primary: true), "Normal first retry must not redirect");
        check(!detour.Redirect(pads, player, 2, Seconds(44), primary: true), "No late diversion");
        check(pads.SequenceEqual(initial), "Rejected detours changed the queue");
        check(detour.Redirect(pads, player, 2, Seconds(45), primary: true) &&
              pads.SequenceEqual(new[] { right, parallel, west, tooFar, forward }), "Prefer another bearing, keep original pad");
        check(detour.Redirect(pads, player, 1, Seconds(60), primary: true, circling: true) &&
              pads.SequenceEqual(new[] { parallel, west, tooFar, forward, right }), "No immediate return to first blocked point");
        check(!detour.Redirect(pads, player, 3, Seconds(100), primary: true), "At most two diversions per hunt");
        foreach (var pair in new Vector3[][] { [forward], [near, right], [forward, parallel, tooFar], [forward, new(float.NaN, 0, 4)] })
        {
            var protectedQueue = new Queue<Vector3>(pair);
            check(!new PotBearingDetour().Redirect(protectedQueue, player, 3, Seconds(80), primary: true)
                  && protectedQueue.SequenceEqual(pair), "Protect sole/near pad and reject invalid or unreachable alternatives");
        }
        check(!PotBearingDetour.MoveOn(1, 100, 5, true) && !PotBearingDetour.MoveOn(2, 3, 5, true)
              && !PotBearingDetour.MoveOn(2, 100, 2, false) && PotBearingDetour.MoveOn(2, 100, 3, false)
              && PotBearingDetour.MoveOn(2, 100, 2, true), "Only move on from blocked distant routes with alternatives");

        const uint zone = ZoneData.NORTHHORN;
        var origin = new Vector3(714.7801f, 69.25489f, 264.17926f);
        var pad = new Vector3(714.698f, 69.24771f, 262.6901f);
        var notice = new PotReveal(origin, zone, t);
        var wait = new PotHuntRecovery();
        check(!wait.Observe(null, zone, t, t) &&
              !wait.Observe(notice, ZoneData.SOUTHHORN, t, t) &&
              !wait.Observe(notice, zone, t + Seconds(1), t + Seconds(2)) &&
              !wait.Observe(notice, zone, t, t - Seconds(1)) &&
              !wait.Observe(notice, zone, t, t + Seconds(30)) &&
              !wait.Observe(new PotReveal(new(float.NaN, 0, 0), zone, t), zone, t, t), "Reject unrelated reveals");
        check(wait.Observe(notice, zone, t, t) && wait.Unresolved, "Start a personal coffer wait");
        check(!PotChestFarm.AwaitingSpawn(notice, zone, t, t, t + Seconds(16)) &&
              wait.Waiting(t + Seconds(16)), "Recovery covers the old reveal timeout");
        check(notice.Matches(pad, zone, t + Seconds(20)) &&
              PotTreasureFilter.IsOnPotPad(pad, [pad], []) &&
              !notice.Matches(pad + forward, zone, t + Seconds(20)) &&
              !PotTreasureFilter.IsOnPotPad(pad + forward, [pad], []), "Keep the personal origin and pad filters");
        check(!wait.Observe(notice, zone, t, t + Seconds(25)) && wait.Waiting(t + Seconds(29.9))
              && !wait.Waiting(t + Seconds(30)), "No unbounded extension from the same notification");
        wait.Resolved();
        var later = notice with { At = t + Seconds(40) };
        check(wait.Observe(later, zone, t, later.At), "Next reveal independent");
        wait.Resolved();
        check(!wait.Waiting(later.At) && !wait.Unresolved && !wait.Observe(later, zone, t, later.At), "Opened coffer must not re-arm");

        var bonus = new PotHuntRecovery();
        check(!bonus.BonusExpired(t + Seconds(490), false) && bonus.Remaining(t, Seconds(500)) == Seconds(500), "No primary timeout change");
        var start = t + Seconds(90);
        bonus.BeginBonus(start);
        check(!bonus.Observe(later, zone, t, start), "No carryover from primary");
        foreach (var duration in new[] { 154, 187, 490, 499 })
            check(bonus.BonusExpired(start + Seconds(duration), false) == (duration >= 240), "Logged bonus elapsed time");
        check(bonus.Remaining(start, Seconds(100)) == Seconds(100) &&
              bonus.Remaining(start + Seconds(230), Seconds(320)) == Seconds(10), "Keep the earlier of the two deadlines");
        check(!bonus.BonusExpired(start + Seconds(239.9), false) &&
              bonus.BonusExpired(start + Seconds(240), false) && !bonus.BonusExpired(start + Seconds(240), true)
              && bonus.BonusExpired(start + Seconds(270), true), "Only allow bounded finishing grace");
        var expired = notice with { At = start + Seconds(241) };
        check(!bonus.Observe(expired, zone, t, expired.At), "A notification after the deadline cannot revive a bonus search");
        var late = notice with { At = start + Seconds(239) };
        check(bonus.Observe(late, zone, t, late.At), "Valid last-second reveal");
        bonus.BeginBonus(late.At);
        check(!bonus.BonusExpired(start + Seconds(250), false) && bonus.BonusExpired(start + Seconds(269), false),
              "Falling back must not cancel a pending reveal or restart the clock");
        bonus.Resolved();
        check(bonus.BonusExpired(start + Seconds(250), false), "No extra search after opening");
        Console.WriteLine("Pot A1/A3/A4: queue order, anti-loop, personal reveal, original spawn timeout and four bonus timings passed.");
    }
}
