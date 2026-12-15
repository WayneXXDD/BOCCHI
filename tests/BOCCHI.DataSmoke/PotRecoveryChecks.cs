using BOCCHI.Modules.Automator.Pots;
using System.Numerics;

static class PotRecoveryChecks
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool result)
        {
            if (!result) throw new InvalidOperationException($"Pot recovery failed at {checks}");
            checks++;
        }

        var search = new PotSearchProgress();
        var p = Vector3.Zero;
        bool Read(int n, PotHintDirection dir = PotHintDirection.East)
            => search.Observe(p, dir, PotHintDistance.BeyondFar, n);
        Check(!Read(10, PotHintDirection.SouthEast));
        Check(!Read(2));
        Check(!Read(2));
        Check(Read(2));
        search.Skip(p);
        Check(search.Skipped(p) && !search.Skipped(Vector3.One));
        Check(!Read(2));
        Check(!Read(2));
        Check(!Read(1));
        p.X = 4;
        Check(!Read(1));
        Check(!Read(1, PotHintDirection.North));
        Check(!search.Observe(p, PotHintDirection.North, PotHintDistance.Far, 1));

        var route = new PotDetourBudget();
        var now = DateTimeOffset.UnixEpoch;
        for (int i = 0; i < 3; ++i)
        {
            Check(!route.Waiting(p, now));
            Check(route.Exhausted(p, now) == (i == 2));
            Check(route.Waiting(p, now.AddMilliseconds(1999)));
            now = now.AddSeconds(2);
        }
        Check(!route.Waiting(Vector3.Zero, now.AddSeconds(-1)) && !route.Retrying);

        var cycle = new PotCycleSnapshot { HasKnownAnchor = true, PredictedNextPotFateId = 2073, PredictedNextSpawnAt = now };
        bool Hold(int seconds, int remaining, bool wanted = true)
            => PotRecovery.HoldRotation(TimeSpan.FromSeconds(remaining), false,
                PotTimingPolicy.ShouldPreposition(cycle, now.AddSeconds(seconds), 3, wanted),
                TimeSpan.FromSeconds(-seconds));
        Check(Hold(4, 480));
        Check(Hold(-180, 600));
        Check(!Hold(-181, 600));
        Check(!Hold(4, 300));
        Check(!Hold(-120, 400));
        Check(!Hold(301, 600));
        Check(!Hold(4, 480, false));
        Check(PotRecovery.HoldRotation(TimeSpan.FromMinutes(8), true, false, TimeSpan.MaxValue));

        for (int i = 0; i < 32; ++i)
        {
            bool Bit(int mask) => (i & mask) != 0;
            Check(PotRecovery.RequestRotation(Bit(1), Bit(2), Bit(4), Bit(8), Bit(16))
                == ((i & 3) == 2 || (i & 28) == 28));
        }

        var key = PotRecovery.CandidateKey(1, [2072,2073], [2073]);
        Check(key == PotRecovery.CandidateKey(1, [2073,2072,2072], [2073]));
        Check(key != PotRecovery.CandidateKey(1, [2073], [2073]));
        Check(key != PotRecovery.CandidateKey(2, [2072,2073], [2073]));
        Check(key != PotRecovery.CandidateKey(1, [2072,2073], []));
        Console.WriteLine($"Pot recovery: {checks} checks passed");
    }
}
