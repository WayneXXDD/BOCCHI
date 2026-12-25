using BOCCHI.Data;
using BOCCHI.Modules.StateManager;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.Automation.NeoTaskManager;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using Ocelot.Chain;
using Ocelot.IPC;
using System;
using System.Numerics;

namespace BOCCHI.Modules.Automator.Pots;

/// <summary>
/// Travels to a ring around the next magic pot before it spawns and waits
/// there. When the pot appears the activity ends and the automator picks the
/// live pot FATE up like any other FATE.
/// </summary>
public sealed class PotWaitActivity : Activity
{
    public const float PrepositionMinRadius = 12f;

    public const float PrepositionMaxRadius = 32f;

    private readonly PotZoneData.PotFate pot;

    private readonly Func<bool> stillWanted;

    private readonly Vector3 standPosition;
    private readonly bool closeStand;
    private Vector3? projectedStand;

    // The mesh may round a valid ring position onto a nearby tile outside its radius.
    // Only accept that specific destination, on the same floor, within a bounded margin.
    internal static bool Arrived(Vector3 player, Vector3 center, Vector3? projected, bool closeStand = false)
    {
        var distance = PotTreasureFilter.Distance2D(player, center);
        return distance <= (closeStand ? CloseStandRadius : PrepositionMaxRadius) ||
               (distance <= PrepositionMaxRadius + 8f && projected is { } point &&
                PotTreasureFilter.Distance2D(point, center) <= PrepositionMaxRadius + 8f &&
                PotPadRoute.Near(player, point, 2f, 2f));
    }

    public PotWaitActivity(
        EventData data,
        PotZoneData.PotFate pot,
        Lifestream lifestream,
        NavigationClient vnav,
        AutomatorModule module,
        Func<bool> stillWanted)
        : base(data, lifestream, vnav, module)
    {
        this.pot = pot;
        this.stillWanted = stillWanted;
        // The base constructor treats a player already inside a FATE as
        // participating; a pot wait never fights.
        state = ActivityState.Idle;
        var player = Svc.Objects.LocalPlayer?.Position ?? pot.Center;
        closeStand = module.Config.ShouldFarmPotChests && module.RunMode != AutomatorRunMode.Completionist;
        standPosition = GetStandPosition(pot.Center, player, Random.Shared.NextSingle(), Random.Shared.NextSingle(), closeStand);
        handlers[ActivityState.WaitingForPot] = GetWaitingChain;
        var travel = handlers[ActivityState.Pathfinding];
        handlers[ActivityState.Pathfinding] = states =>
        {
            if (!Arrived(Player.Position, pot.Center, projectedStand, closeStand))
                return travel(states);
            if (IsNavigationActive()) vnav.Stop();
            state = ActivityState.WaitingForPot;
            return GetWaitingChain(states);
        };
    }

    public uint PotFateId => pot.Id;
    internal bool AtStand(Vector3 player) =>
        state == ActivityState.WaitingForPot && Arrived(player, pot.Center, projectedStand, closeStand);

    private const float CloseStandRadius = 16f;

    /// <summary>
    /// A random point 12-32 yalms from the pot, or the player's own position
    /// when they already stand in that ring.
    /// </summary>
    public static Vector3 GetStandPosition(Vector3 potCenter, Vector3 from, float rangeRoll, float angleRoll)
        => GetStandPosition(potCenter, from, rangeRoll, angleRoll, false);

    // Stand on the inner edge of the same ring when hunting coffers. In short
    // encounters a 32y wait can spend much of the fight on another approach.
    internal static Vector3 GetStandPosition(Vector3 potCenter, Vector3 from, float rangeRoll, float angleRoll, bool closeStand)
    {
        var distance = PotTreasureFilter.Distance2D(from, potCenter);
        var maximum = closeStand ? CloseStandRadius : PrepositionMaxRadius;
        if (distance >= PrepositionMinRadius && distance <= maximum)
        {
            return from;
        }

        var range = PrepositionMinRadius + rangeRoll * (maximum - PrepositionMinRadius);
        var angle = angleRoll * MathF.PI * 2f;
        return potCenter + new Vector3(MathF.Cos(angle) * range, 0f, MathF.Sin(angle) * range);
    }

    public override bool IsValid()
    {
        return stillWanted();
    }

    public override string GetName()
    {
        return string.Format(module.T("panel.pots.waiting_for"), module.T($"panel.pots.names.{pot.Id}"));
    }

    protected override Vector3 GetPosition()
    {
        var floor = vnav.FindPointOnFloor(standPosition with { Y = pot.Center.Y + 10f }, false, 8f);
        projectedStand = floor ?? (closeStand ? standPosition : (Vector3?)null);
        return floor ?? standPosition;
    }

    protected override float GetRadius()
    {
        return PrepositionMaxRadius;
    }

    protected override ActivityState GetPostPathfindingState()
    {
        return ActivityState.WaitingForPot;
    }

    protected override bool IsActivityTarget(IBattleNpc obj)
    {
        return false;
    }

    protected override TaskManagerTask GetPathfindingWatcher(StateManagerModule states)
    {
        long? startedAt = null;
        var observedNavigation = false;
        return new TaskManagerTask(() =>
        {
            if (!module.IsEnabled || !IsValid())
            {
                vnav.Stop();
                return true;
            }

            if (Arrived(Player.Position, pot.Center, projectedStand, closeStand))
            {
                if (module.Config.StayMountedWhileWaiting)
                {
                    vnav.Stop();
                }
                else
                {
                    StopAtArrivalAndTryDismount("Pots.WaitArrivalDismount");
                }

                return true;
            }

            var now = Environment.TickCount64;
            startedAt ??= now;
            observedNavigation |= IsNavigationActive();
            if (!IsNavigationActive()
                && !FateNavigationPolicy.IsInsideNavigationStartGrace(observedNavigation, now - startedAt.Value))
            {
                throw new VnavmeshStoppedException();
            }

            return false;
        }, new TaskManagerConfiguration { TimeLimitMS = 300000, ShowError = false });
    }

    private Func<Chain> GetWaitingChain(StateManagerModule states)
    {
        return () => Chain.Create("Pots:WaitForSpawn")
            .Then(new TaskManagerTask(() =>
            {
                if (!module.IsEnabled || !IsValid())
                {
                    return true;
                }

                if (Svc.Condition[ConditionFlag.Mounted] && !module.Config.StayMountedWhileWaiting)
                {
                    StopAtArrivalAndTryDismount("Pots.WaitDismount");
                }

                return false;
            }, new TaskManagerConfiguration { TimeLimitMS = int.MaxValue, ShowError = false }))
            .Then(_ => state = ActivityState.Done);
    }
}
