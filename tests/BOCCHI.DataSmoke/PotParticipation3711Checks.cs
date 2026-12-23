using BOCCHI.Data;
using BOCCHI.Modules.Automator.Pots;
using System.Numerics;

internal static class PotParticipation3711Checks
{
    internal static void Run(Action<bool, string> check)
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        var rising = new EventProgress();
        rising.samples.Add(new(54, now.AddSeconds(-4)));
        rising.samples.Add(new(67, now.AddSeconds(-2)));
        rising.samples.Add(new(80, now));
        foreach (var pot in PotZoneData.PotFates)
        {
            var id = pot.Id;
            var zone = pot.TerritoryId;
            uint other = zone == ZoneData.NORTHHORN ? ZoneData.SOUTHHORN : ZoneData.NORTHHORN;
            var camp = ZoneData.StartingLocations[zone];
            var wait = pot.Center + Vector3.UnitX * 31.28f;
            var close = PotWaitActivity.GetStandPosition(pot.Center, wait, 0.5f, 0, true);
            check(Vector3.Distance(close, pot.Center) is >= 13.99f and <= 14.01f &&
                  PotWaitActivity.GetStandPosition(pot.Center, wait, 0.5f, 0) == wait &&
                  !PotWaitActivity.Arrived(wait, pot.Center, null, true) &&
                  PotWaitActivity.Arrived(close, pot.Center, null, true) &&
                  PotWaitActivity.Arrived(wait, pot.Center, wait, true) &&
                  !PotWaitActivity.Arrived(wait, pot.Center, wait + 4 * Vector3.UnitY, true),
                  "A5 inner ring, unchanged legacy wait and bounded mesh fallback");
            check(PotParticipation.CanJoinHere(true, false, false, id, zone, wait) &&
                  !PotParticipation.CanJoinHere(false, false, false, id, zone, wait) &&
                  !PotParticipation.CanJoinHere(true, true, false, id, zone, wait) &&
                  !PotParticipation.CanJoinHere(true, false, true, id, zone, wait) &&
                  !PotParticipation.CanJoinHere(true, false, false, id, other, wait) &&
                  !PotParticipation.CanJoinHere(true, false, false, id, zone, camp),
                  "A5 only stage combat near the enabled pot, honoring delay and manual travel");
            var grace = PotParticipation.AllowRewardGrace(true, id, zone);
            check(grace && !PotParticipation.AllowRewardGrace(false, id, zone) &&
                  !PotParticipation.AllowRewardGrace(true, id, other) &&
                  !PotPadRoute.WaitForReward(TimeSpan.FromSeconds(25), false) &&
                  PotPadRoute.WaitForReward(TimeSpan.FromMilliseconds(39999), grace) &&
                  !PotPadRoute.WaitForReward(TimeSpan.FromSeconds(40), grace),
                  "A5 late reward after FATE removal, never wait forever");

            bool Late(EventProgress history, bool enabled = true, bool committed = false,
                float age = 0, float radius = 38, int progress = 80)
                => PotParticipation.TooLateToDepart(enabled, committed, id, zone, camp, radius,
                    progress, history, now.AddSeconds(age));
            check(Late(rising) && !Late(rising, enabled: false) && !Late(rising, committed: true) &&
                  !Late(rising, age: 3) && !Late(rising, age: -1) &&
                  !Late(rising, radius: float.NaN) && !Late(rising, progress: 74) &&
                  !Late(new EventProgress()) &&
                  !PotParticipation.TooLateToDepart(true, false, id, zone, wait, 38, 80, rising, now) &&
                  !PotParticipation.TooLateToDepart(true, false, id, other, camp, 38, 80, rising, now),
                  "A5 only distant NEW trips with fresh reliable progress can be skipped");
            foreach (var (start, middle, span) in new (int, int, int)[]
                     { (78, 79, 4), (60, 70, 2), (60, 70, 15), (76, 75, 4), (60, 80, 4) })
            {
                var history = new EventProgress();
                history.samples.Add(new(start, now.AddSeconds(-span)));
                history.samples.Add(new(middle, now.AddSeconds(-span / 2d)));
                history.samples.Add(new(80, now));
                check(!Late(history), "A5 ignore stalled, burst-only, sparse or non-monotonic progress");
            }
        }
        var medium = new EventProgress();
        medium.samples.Add(new(64, now.AddSeconds(-4)));
        medium.samples.Add(new(72, now.AddSeconds(-2)));
        medium.samples.Add(new(80, now));
        check(!PotParticipation.TooLateToDepart(true, false, 2072, ZoneData.NORTHHORN,
                ZoneData.StartingLocations[ZoneData.NORTHHORN], 38, 80, medium, now),
              "A5 use the nearby shard landing rather than the full distance from camp");
        check(!PotParticipation.AllowRewardGrace(true, 2079, ZoneData.NORTHHORN) &&
              !PotParticipation.CanJoinHere(true, false, false, 2079, ZoneData.NORTHHORN, Vector3.Zero) &&
              !PotParticipation.TooLateToDepart(true, false, 2079, ZoneData.NORTHHORN, Vector3.Zero,
                  38, 80, rising, now), "A5 ordinary FATE untouched");
        Console.WriteLine("Pot A5: four zone/FATE pairs, close waits, join gates, reward grace and late departure guards passed.");
    }
}
