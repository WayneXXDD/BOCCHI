using BOCCHI.Data;
using BOCCHI.Modules.Automator;
using BOCCHI.Modules.Automator.Pots;

internal static class PotCampExit3721Checks
{
    internal static void Run(Action<bool, string> check)
    {
        var cfg = new AutomatorConfig { PotRotation = true, PotAlternate = true, PotRetries = 1, PotWait = 10 };
        var start = new DateTimeOffset(2026, 12, 28, 17, 22, 22, TimeSpan.FromHours(8));
        var blocked = start.AddMinutes(11);
        var islands = new PotIslands();
        var tracker = new PotCycleTracker();
        var north = new PotIsland(ZoneData.NORTHHORN, 101);
        var south = new PotIsland(ZoneData.SOUTHHORN, 102);
        void Enter(PotIsland id, DateTimeOffset at)
        {
            islands.Unbind(tracker);
            check(!islands.Bind(tracker, id, at) && islands.Bind(tracker, id, at.AddMilliseconds(500)),
                "Pot camp exit requires a stable island ID");
        }
        void Observe(PotIsland id, uint fate, DateTimeOffset at)
        {
            islands.Observe(tracker.Update(id.Territory, fate, at, at), at);
            tracker.Update(id.Territory, 0, at, at);
        }

        Enter(south, start.AddSeconds(-1));
        check(islands.Target(blocked, cfg, false, true) == 0, "No camp exit without a local timer");
        Observe(south, 1976, start);
        check(!islands.Ready && islands.Target(blocked, cfg, false) == 0,
            "No regular rotation after a failed hunt");
        check(islands.Target(blocked, cfg, false, true) == north.Territory && !islands.Ready,
            "Bounded camp recovery can evaluate a North Horn transfer without adding a win");
        check(islands.Target(blocked, cfg, true, true) == 0 && islands.Target(blocked, cfg, false, false) == 0,
            "Live spawn or lost camp owner invalidates the exit before dispatch");
        cfg.PotRotation = false;
        check(islands.Target(blocked, cfg, false, true) == 0, "Disabled pot rotation");
        cfg.PotRotation = true;
        cfg.PotAlternate = false;
        check(islands.Target(blocked, cfg, false, true) == 0, "No unrequested same-island probe");
        cfg.PotAlternate = true;
        check(islands.Target(start.AddMinutes(20), cfg, false, true) == 0 &&
            islands.Target(start.AddMinutes(36), cfg, false, true) == 0,
            "Camp recovery respects imminent spawns and stale observation limits");

        var state = new InstanceRotationStateMachine();
        var input = new InstanceRotationInput(true, south.Territory, false, TimeSpan.FromMinutes(170),
            false, TimeSpan.FromMinutes(140), islands.Target(blocked, cfg, false, true));
        state.Update(start, input);
        check(state.Update(blocked, input) == InstanceRotationAction.None, "Unsafe camp exit is held");
        input = input with { CanStart = true };
        check(state.Update(blocked, input) == InstanceRotationAction.RequestExit &&
            state.Update(blocked, input) == InstanceRotationAction.None, "One camp exit command");
        islands.Leaving(blocked, true);
        check(islands.Target(blocked, cfg, false, true) == 0, "No second request mid-transfer");
        islands.TerritoryChanged(tracker, 1278);
        state.Update(blocked.AddSeconds(1), input with { TerritoryId = 1278 });
        check(state.Update(blocked.AddSeconds(17), input with { TerritoryId = 1278 }) ==
            InstanceRotationAction.EnterNorthHorn, "North Horn entry after ordinary exit confirmation");
        islands.TerritoryChanged(tracker, north.Territory);
        Enter(north, blocked.AddSeconds(25));
        check(islands.Arrived(blocked.AddSeconds(26), cfg) == false, "Confirmed cross-island transfer");
        Observe(north, 2072, blocked.AddSeconds(27));
        check(islands.Target(blocked.AddMinutes(11), cfg, false, true) == 0, "No return trip from North Horn");
        Enter(south, blocked.AddMinutes(1));
        check(islands.Cooldown > blocked.AddMinutes(1) && islands.Target(blocked.AddMinutes(1), cfg, false, true) == 0,
            "Camp recovery shares the trip cooldown");
        cfg.PotWait = 5;
        check(islands.Target(blocked.AddMinutes(11), cfg, false, true) == 0, "Reject a known poor crossing");
    }
}
