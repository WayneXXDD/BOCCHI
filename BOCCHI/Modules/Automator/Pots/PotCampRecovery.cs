using System;
using System.Numerics;
using BOCCHI.Data;
using BOCCHI.Enums;
using ECommons.DalamudServices;
using Dalamud.Game.ClientState.Conditions;

namespace BOCCHI.Modules.Automator.Pots;

// One budget for the pot's Return, idle return and next departure. Rebuilding
// an Ocelot chain at the same position must not start three more attempts.
internal sealed class PotCampRecovery(int generation)
{
    private const int Attempts = 3;
    private int failures;
    private long blockedAt, retryAt;
    private Vector3 origin, direction;
    private readonly Vector3[] tried = new Vector3[Attempts];

    internal bool Current(NavigationClient nav) => nav.Mapping != null && nav.Generation == generation;
    internal static bool Eligible(bool pot, bool enabled, bool independent, uint territory, bool mapping)
        => pot && enabled && !independent && territory == ZoneData.SOUTHHORN && mapping;
    internal static bool Base(AethernetData source)
        => source.Aethernet == Aethernet.BaseCamp && source.BaseId == 2014664;

    internal PotCampApproach? Begin(NavigationClient nav, AethernetData source)
        => Base(source) ? new PotCampApproach(this, nav, source) : null;

    internal void Clear() => (failures, blockedAt, retryAt) = (0, 0, 0);

    internal bool Blocked(Vector3 player)
    {
        if (failures > 0 && Vector3.DistanceSquared(origin, player) > 30 * 30) Clear();
        return failures == Attempts;
    }

    internal bool CanExit(long now, Vector3 player, Vector3 center)
        => Blocked(player) && now - blockedAt is >= 0 and < 120000
           && Vector3.Distance(player, center) is > 4.2f and <= 30;

    internal bool Waiting(long now) => now < retryAt;

    internal Vector3 Candidate(Vector3 player, Vector3 center)
    {
        if (failures == 0)
        {
            origin = player;
            var delta = new Vector3(player.X - center.X, 0, player.Z - center.Z);
            direction = delta.LengthSquared() > 0.01f ? Vector3.Normalize(delta) : Vector3.UnitX;
        }
        // Fix the fan at first contact. Turning or moving during a retry must
        // not bring the next probe back to an already rejected point.
        var side = new Vector3(-direction.Z, 0, direction.X);
        var ray = failures == 0 ? direction : (direction + (failures == 1 ? side : -side)) * 0.70710678f;
        return center + 3.5f * ray;
    }

    internal Vector3 Project(Vector3 center, Vector3 raw, Vector3? snapped)
    {
        if (snapped is not { } p || !(Vector3.DistanceSquared(raw, p) <= 1.2f * 1.2f)
            || Vector3.Distance(p, center) > 3.9f) return raw;
        for (var i = 0; i < failures; i++)
            if (Vector3.DistanceSquared(p, tried[i]) < 1) return raw;
        return p;
    }

    internal void Failed(Vector3 point, long now)
    {
        tried[failures++] = point;
        retryAt = now + 1500;
        if (failures == Attempts) blockedAt = now;
    }

    internal static NavigationPlan WalkInstead(NavigationPlan plan)
        => plan.Type is NavigationType.ReturnWalk or NavigationType.ReturnTeleportWalk ||
           plan.Type == NavigationType.WalkTeleportWalk && plan.SourceAethernet == Aethernet.BaseCamp
            ? plan with { Type = NavigationType.Walk, SourceAethernet = Aethernet.Unknown,
                DestinationAethernet = Aethernet.Unknown, UsedFallback = true,
                FallbackReason = "South Horn pot camp approach exhausted" }
            : plan;
}

internal sealed class PotCampApproach(PotCampRecovery budget, NavigationClient nav, AethernetData source)
{
    private long? started;
    private long nextPoll, lastMotion;
    private Vector3 goal;
    private float bestDistance;
    private bool travelling;
    internal bool Reached { get; private set; }
    internal bool Valid => budget.Current(nav) && Svc.ClientState.TerritoryType == ZoneData.SOUTHHORN;

    internal bool Poll()
    {
        if (!Valid || Svc.Objects.LocalPlayer is not { IsDead: false, IsTargetable: true } player ||
            Svc.Condition[ConditionFlag.InCombat] || Svc.Condition[ConditionFlag.BetweenAreas] ||
            Svc.Condition[ConditionFlag.BetweenAreas51]) return true;
        var now = Environment.TickCount64;
        if (now < nextPoll) return false;
        var done = Tick(now, player.Position, ZoneData.GetAethernetShardApproachPosition(source));
        if (done && !Reached)
            Svc.Log.Warning($"[Pots] South camp approach ended before interaction range. Blocked={budget.Blocked(player.Position)}.");
        return done;
    }

    internal void Cancel()
    {
        if (travelling && budget.Current(nav) && nav.Mapping?.MovingTo(goal) == true)
            nav.Stop();
        travelling = false;
    }

    internal bool Tick(long now, Vector3 player, Vector3 center)
    {
        if (!budget.Current(nav) || nav.Mapping is not { } mtr) return true;
        if (now < nextPoll) return false;
        nextPoll = now + 250;
        started ??= now;
        var distance = Vector3.Distance(player, center);
        if (!float.IsFinite(distance)) return true;
        if (distance <= AethernetData.DISTANCE)
        {
            Cancel();
            budget.Clear();
            Reached = true;
            return true;
        }
        var blocked = budget.Blocked(player);
        if (blocked || now - started.Value >= 50000)
        {
            if (!blocked && travelling && mtr.MovingTo(goal))
                budget.Failed(goal, now);
            Cancel();
            return true;
        }
        if (travelling)
        {
            if (mtr.MovingTo(goal))
            {
                if (distance <= bestDistance - 1)
                {
                    bestDistance = distance;
                    lastMotion = now;
                }
                if (now - lastMotion < 6000) return false;
                Cancel();
            }
            else if (mtr.HasWork || !mtr.Ready())
                return false;
            travelling = false;
            budget.Failed(goal, now);
            return budget.Blocked(player);
        }
        if (budget.Waiting(now) || mtr.HasWork || !mtr.Ready()) return false;
        var raw = budget.Candidate(player, center);
        goal = budget.Project(center, raw, mtr.Nearest(raw, 1.2f, 1.2f));
        if (!mtr.TryMoveWhenIdle(goal, out var submitted))
        {
            if (submitted) budget.Failed(goal, now);
            else nextPoll = now + 1000;
            return budget.Blocked(player);
        }
        bestDistance = distance;
        lastMotion = now;
        travelling = true;
        return false;
    }
}
