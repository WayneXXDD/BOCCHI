using System.Numerics;
using BOCCHI.Modules.Automator.Pots;
using Choice = BOCCHI.Modules.Automator.Pots.PotBonusCorridor.Decision;

internal static class PotBonus3712Checks
{
    internal static void Run(Action<bool, string> check)
    {
        var left = TimeSpan.FromSeconds(90);
        foreach (var phase in Enum.GetValues<PotChestFarmPhase>())
        {
            var searching = phase is PotChestFarmPhase.SearchingCandidates or PotChestFarmPhase.BlindSweep;
            check(PotBonusDefense.CanWait(true, true, false, false, phase) == searching &&
                !PotBonusDefense.CanWait(false, true, false, false, phase) &&
                !PotBonusDefense.CanWait(true, false, false, false, phase) &&
                !PotBonusDefense.CanWait(true, true, true, false, phase) &&
                !PotBonusDefense.CanWait(true, true, false, true, phase),
                $"Bonus defense scope: {phase}");
        }

        // Synthetic combat flag chatter. Never resume attacks on short pulses.
        var defense = new PotBonusDefense();
        check(!defense.Muted && !defense.Resume(0), "No delay for initial attack");
        for (var i = 0; i < 5; i++)
        {
            var t = i * 600;
            check(defense.WaitingForPeace(t, left) && defense.Muted &&
                defense.WaitingForPeace(t + 440, left) &&
                !defense.Resume(t + 450) && !defense.Resume(t + 599) && defense.Muted,
                "Short combat pulse keeps navigation and external rotations paused");
        }
        check(defense.Resume(3200) && !defense.Muted && !defense.Resume(3250),
            "Resume external rotation once on confirmed combat");
        check(defense.WaitingForPeace(5000, left) && defense.WaitingForPeace(5899, left) &&
            !defense.WaitingForPeace(5900, left), "Stable peace releases navigation after 900 ms");
        defense = default;
        check(defense.WaitingForPeace(0, left) && !defense.WaitingForPeace(10, TimeSpan.Zero),
            "Quiet period never extends bonus deadline");

        // Synthetic origin with two of the observed west pads, same corridor.
        var player = new Vector3(-300, 139, 810);
        var first = new Vector3(-732.2048f, 139, 828.8491f);
        var next = new Vector3(-785.997f, 162.39513f, 790.5948f);
        var side = player + new Vector3(0, 0, 160);
        var pads = new Queue<Vector3>([first, next, side]);
        var corridor = new PotBonusCorridor();
        check(corridor.Blocked(pads, player, 1, 0, left) == Choice.Retry &&
            corridor.Blocked(pads, player, 2, 2000, left) == Choice.Retry &&
            corridor.Blocked(pads, player, 3, 4000, left) == Choice.Redirect &&
            pads.SequenceEqual([side, next, first]), "Normal diversion keeps all candidates");
        pads.Dequeue();
        check(corridor.Blocked(pads, player, 1, 6500, left) == Choice.Retry &&
            corridor.Blocked(pads, player, 2, 8500, left) == Choice.MoveOn &&
            pads.SequenceEqual([next, first]), "Require two new blocks before moving on");
        check(corridor.Blocked(new Queue<Vector3>([next]), player, 3, 9000, left) == Choice.Retry,
            "Sole pad always gets its original budget");
        check(corridor.Blocked(pads, player, 2, 9200, TimeSpan.Zero) == Choice.Retry,
            "Never divert on timeout");

        foreach (var (where, goal, when) in new (Vector3, Vector3, long)[]
        {
            (player, first, 3000), (player, side, 3000), (player, next, 47000),
            (player + Vector3.UnitY * 5, next, 3000), (player + Vector3.UnitX * 11, next, 3000),
            (player, player - Vector3.UnitX * 10, 3000), (player, new Vector3(float.NaN), 3000)
        })
        {
            corridor = new();
            corridor.Blocked(new([first, next]), player, 1, 0, left);
            corridor.Blocked(new([first, next]), player, 2, 2000, left);
            check(corridor.Blocked(new([goal, first]), where, 1, when, left) == Choice.Retry &&
                corridor.Blocked(new([goal, first]), where, 2, when + 1000, left) == Choice.Retry,
                "No transfer to same pad, new heading, expired route, other floor, new origin or nearby pad");
        }

        corridor = new();
        corridor.Blocked(new([first, next]), player, 1, 0, left);
        corridor.Blocked(new([first, next]), player, 2, 2000, left);
        pads = new([next, side, first]);
        check(corridor.Blocked(pads, player, 1, 3000, left) == Choice.Redirect &&
            pads.SequenceEqual([side, first, next]), "Alternative bearing preferred after new confirmed block");
        corridor.Forget();
        check(corridor.Blocked(new([next, first]), player, 1, 4000, left) == Choice.Retry &&
            corridor.Blocked(new([next, first]), player, 2, 5000, left) == Choice.Retry,
            "Combat interrupts stale corridor observation");

        // Simulate the two branches of ExhaustedPaths. Only threat=true reaches
        // Blocked(), but both branches advance the same steering attempt count.
        var steering = new PotSteering();
        corridor = new();
        check(steering.Retry(0, 200, false) && steering.Retry(1000, 200, true) &&
            corridor.Blocked(new([first, next]), player, steering.Attempts, 1000, left) == Choice.Retry &&
            corridor.Blocked(new([next, side, first]), player, 1, 3000, left) == Choice.Retry,
            "One timeout plus one blocked path cannot train an early redirect");
        corridor = new();
        corridor.Blocked(new([first, next]), player, 1, 0, left);
        corridor.Blocked(new([first, next]), player, 2, 2000, left);
        steering.Reset();
        check(steering.Retry(3000, 200, false) && steering.Retry(4000, 200, true) &&
            corridor.Blocked(new([next, first]), player, steering.Attempts, 4000, left) == Choice.Retry &&
            steering.Retry(7000, 200, true) &&
            corridor.Blocked(new([next, first]), player, steering.Attempts, 7000, left) == Choice.MoveOn,
            "After a timeout, moving on still requires two confirmed blocks on the new pad");
    }
}
