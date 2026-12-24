using BOCCHI.Data;
using BOCCHI.Modules.Automator;
using BOCCHI.Modules.Automator.Pots;

internal static class PotEntry3712Checks
{
    internal static void Run(Action<bool, string> check)
    {
        foreach (var state in Enum.GetValues<AutomatorRunState>())
            check(PotEntry.CanRequest(state, false, false, false) == (state == AutomatorRunState.Running),
                "A3 excludes starting, stopping and stopped requests, even before the activity is disposed.");
        foreach (var mode in Enum.GetValues<AutomatorRunMode>())
        for (var flags = 0; flags < 16; ++flags)
        {
            var allowed = PotEntry.Enabled(mode, (flags & 1) != 0, (flags & 2) != 0,
                (flags & 4) != 0, (flags & 8) != 0);
            check(allowed == (mode != AutomatorRunMode.Completionist && flags == 3),
                "A3 respects treasure, RSR, manual and delayed departure settings.");
        }
        foreach (var pot in PotZoneData.PotFates)
        {
            uint zone = pot.TerritoryId;
            uint other = zone == ZoneData.NORTHHORN ? ZoneData.SOUTHHORN : ZoneData.NORTHHORN;
            var id = pot.Id;
            check(PotEntry.CanEngage(id, zone, id, 7, 2, 5, true) && !PotEntry.CanEngage(id, zone, id, 7.1f, 2, 5, true) &&
                  PotEntry.CanEngage(id, zone, id, 10, 2, 8, true) && !PotEntry.CanEngage(id, zone, id, 10, 2, 5, true) &&
                  !PotEntry.CanEngage(id, other, id, 3, 1, 5, true) && !PotEntry.CanEngage(id, zone, 0, 3, 1, 5, true) &&
                  !PotEntry.CanEngage(id, zone, id + 1, 3, 1, 5, true) && !PotEntry.CanEngage(2079, zone, 2079, 1, 1, 5, true) &&
                  !PotEntry.CanEngage(id, zone, id, float.NaN, 1, 5, true) && !PotEntry.CanEngage(id, zone, id, 3, 80, 5, true),
                "A3 only the current pot on the current island at the configured range.");
            var requested = false;
            var count = 0;
            void Tick(bool stopped = false, bool mounted = false, bool running = true, int progress = 93,
                uint? target = null, bool early = true, float distance = 6, uint? current = null)
            {
                if (PotEntry.CanRequest(AutomatorRunState.Running, stopped, requested, mounted) && PotEntry.IsLive(running, progress) &&
                    FateTravelTargetPolicy.ShouldPursue(id, target ?? id) &&
                    PotEntry.CanEngage(id, zone, current ?? id, distance, 1, 5, early))
                {
                    requested = true;
                    ++count;
                }
            }

            Tick(mounted: true);
            Tick(target: 0);
            Tick(target: id + 1);
            Tick(stopped: true);
            Tick(running: false);
            Tick(progress: 100);
            check(count == 0, "A3 no request on mount, no enemy, wrong enemy, cancellation or event end.");
            Tick();
            Tick(early: false);
            Tick(stopped: true, early: false);
            check(count == 1 && PotRecovery.RequestRotation(false, requested, false, false, false) &&
                  !PotRecovery.RequestRotation(false, false, false, false, false) &&
                  !PotRecovery.RequestRotation(true, requested, false, false, false),
                "A3 watcher and participation request once, and existing RSR policy releases at cleanup.");

            requested = false;
            count = 0;
            Tick(distance: 12);
            Tick(early: false, distance: 12, current: 0);
            Tick(early: false, distance: 12, current: id + 1);
            Tick(early: false, distance: 12, target: 0);
            Tick(early: false, distance: 12, target: id + 1);
            Tick(early: false, stopped: true, distance: 12);
            Tick(early: false, mounted: true, distance: 12);
            Tick(early: false, running: false, distance: 12);
            Tick(early: false, progress: 100, distance: 12);
            check(count == 0, "A3 normal entry still rejects cancellation, mount, missing enemy or wrong/ended FATE.");
            Tick(early: false, distance: 12);
            Tick(early: false, distance: 12);
            check(count == 1, "A3 already attacked outside 5y: regular entry starts RSR once without approaching.");

            requested = false;
            count = 0;
            var kept = !CombatAutomationPolicy.ShouldAcquireTarget(false, true);
            var selectedDistance = kept ? 15 : 3;
            Tick(distance: selectedDistance);
            check(kept && count == 0, "A3 Force Target off preserves the valid far target despite a nearer enemy.");
            Tick(early: false, distance: selectedDistance);
            Tick(early: false, distance: 3);
            check(count == 1, "A3 normal entry accepts a retained far target, then does not double-start on approach.");
        }
    }
}
