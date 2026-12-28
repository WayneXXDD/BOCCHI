using BOCCHI;
using BOCCHI.Data;
using BOCCHI.Enums;
using BOCCHI.Modules.Automator;
using BOCCHI.Modules.Automator.Pots;
using System.Numerics;
using World = MtrRouteChecks.World;

internal static class PotCamp3721Checks
{
    private static readonly Vector3 Origin = new(837.7652f, 73.1223f, -708.66766f);
    private static readonly Vector3 Crystal = new(830.7468f, 72.98389f, -695.97925f);
    private static readonly AethernetData South = Aethernet.BaseCamp.GetData();

    private static (World, NavigationClient, PotCampRecovery) Setup()
    {
        var world = new World { Zone = 1252, MeshZone = 1252, Position = Origin };
        var client = new NavigationClient();
        client.Select(world.Nav, null);
        return (world, client, new PotCampRecovery(client.Generation));
    }

    internal static void Run(Action<bool, string> check)
    {
        for (var mask = 0; mask < 32; mask++)
            check(PotCampRecovery.Eligible((mask & 1) != 0, (mask & 2) != 0, (mask & 4) == 0,
                (mask & 8) != 0 ? ZoneData.SOUTHHORN : ZoneData.NORTHHORN, (mask & 16) != 0) ==
                (mask == 31), "No camp handling outside South MTR pot routes");
        foreach (var (samples, duration) in new[] { (2359, 9294), (832, 3044) })
        {
            var (world, client, budget) = Setup();
            world.FailImmediately = samples == 832;
            world.Projection = Crystal;
            var approach = new PotCampApproach(budget, client, South);
            for (var i = 0; i < samples; i++)
            {
                world.Now = 10000 + (long)i * duration * 1000 / (samples - 1);
                var player = Origin + (i % 2 == 0 ? Vector3.Zero : new Vector3(0.1f, 0, 0));
                world.Leg.TrySetException(new InvalidOperationException("no-local-path"));
                world.Nav.Tick();
                if (approach.Tick(world.Now, player, i % 2 == 0 ? South.Position : Crystal))
                {
                    check(!approach.Reached, "No handoff to Lifestream from a failed approach");
                    approach = new PotCampApproach(budget, client, South);
                }
            }
            check(world.Starts.Count == 3 && world.Starts.Distinct().Count() == 3 && budget.Blocked(Origin),
                "Forced/idle returns and departure must share the same three probes");
            check(world.Starts.All(p => Vector3.Distance(p, Crystal) is > 3.4f and < 3.6f) &&
                Vector3.Distance(world.Starts[0], Origin) < 11.1f && world.Probes == 3, "Walk to player side then two flanks");
            check(!budget.CanExit(world.Now, Origin, Crystal), "No late rotation after recovery window");
            check(!budget.Blocked(Origin + Vector3.UnitX * 36), "Leaving the approach must release the local block");
        }

        var (w, nav, state) = Setup();
        check(state.Begin(nav, new AethernetData { Aethernet = Aethernet.BaseCamp, BaseId = 1 }) == null &&
            state.Begin(nav, Aethernet.Eldergrowth.GetData()) == null, "Other shards use normal approach");
        var a = new PotCampApproach(state, nav, South);
        for (var i = 0; i < 100; i++)
        {
            w.Now += 250;
            w.Nav.Tick();
            var pos = Origin + (i % 2 == 0 ? Vector3.Zero : new Vector3(2, 0, 0));
            if (a.Tick(w.Now, pos, Crystal)) break;
            if (w.Nav.IsStopping) w.AcknowledgeStop();
        }
        check(w.Starts.Count == 3 && w.Stops == 3 && state.CanExit(w.Now, Origin, Crystal),
            "Circling without progress stops each leg and opens a short safe evaluation window");
        check(!state.CanExit(w.Now + 120000, Origin, Crystal) && !state.CanExit(w.Now, Crystal, Crystal),
            "No recovery exit at the shard or outside the time window");
        var blocked = new NavigationPlan(NavigationType.WalkTeleportWalk, Aethernet.BaseCamp,
            Aethernet.Eldergrowth, 30, Origin, Vector3.Zero, false, null, []);
        check(PotCampRecovery.WalkInstead(blocked).Type == NavigationType.Walk &&
            PotCampRecovery.WalkInstead(blocked with { Type = NavigationType.ReturnTeleportWalk }).Type == NavigationType.Walk &&
            PotCampRecovery.WalkInstead(blocked with { SourceAethernet = Aethernet.Eldergrowth }).Type == NavigationType.WalkTeleportWalk,
            "Only bypass the inaccessible camp for the next pot");

        (w, nav, state) = Setup();
        a = new PotCampApproach(state, nav, South);
        w.Foreign = true;
        for (var i = 0; i < 10; i++) a.Tick(w.Now += 1000, Origin, Crystal);
        check(w.Starts.Count == 0 && !state.Blocked(Origin) && w.Stops == 0 && w.Nav.Submissions == 0,
            "Foreign movement neither consumes retries nor receives a stop");
        w.Foreign = false;
        w.Ground = false;
        a.Tick(w.Now += 1500, Origin, Crystal);
        check(w.Starts.Count == 0, "No movement on unavailable mesh");
        w.Ground = true;
        a.Tick(w.Now += 1500, Origin, Crystal);
        check(w.Starts.Count == 1, "First accepted request after busy period");
        for (var i = 0; i < 9; i++)
            check(!a.Tick(w.Now += 1250, Vector3.Lerp(Origin, Crystal, i * 0.08f), Crystal), "Normal slow progress");
        check(w.Stops == 0 && a.Tick(w.Now += 250, w.Starts[0], Crystal) && a.Reached && w.Stops == 1,
            "Wait for actual arrival, stop and permit interaction");
        (w, nav, state) = Setup();
        a = new PotCampApproach(state, nav, South);
        a.Tick(w.Now, Origin, Crystal);
        nav.Select(null, null);
        check(a.Tick(w.Now += 1000, Origin, Crystal) && !a.Reached && !state.Current(nav) &&
            w.Starts.Count == 1 && w.Stops == 0, "No calls from a stale generation after provider switch");
        Console.WriteLine("MTR pot camp: stationary retry scenarios 2359/832 -> 3/3, scope, handoff, timeout, fallback and reset passed.");
    }
}
