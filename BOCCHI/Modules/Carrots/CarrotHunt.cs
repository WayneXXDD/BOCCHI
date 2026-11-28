using BOCCHI.ActionHelpers;
using BOCCHI.Chains;
using BOCCHI.Modules.Automator;
using BOCCHI.Modules.StateManager;
using BOCCHI.Data;
using BOCCHI.Enums;
using BOCCHI.ItemHelpers;
using BOCCHI.Pathfinding;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.Automation.NeoTaskManager;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Ocelot.Chain;
using Ocelot.Chain.ChainEx;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace BOCCHI.Modules.Carrots;

public class CarrotHunt(CarrotsModule module) : Hunter(module)
{
    private const int BunnyChestSpawnTimeoutMs = 8000;

    private const int BunnyChestApproachTimeoutMs = 10000;

    private const int BunnyChestInteractionTimeoutMs = 10000;

    private const float BunnyChestSearchRadius = 10f;

    private readonly Dictionary<uint, Vector3> knownNodePositions = [];

    private uint nodeTerritory;

    private bool runtimeNodesLoaded;

    private bool missingNorthHornNodeWarningShown;


    private readonly CarrotTravelProgress travelProgress = new();

    private readonly CarrotWalkStuckWatch northWatch = new(new(
        TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(18), 2));
    private readonly CarrotNavigationRecovery navigationRecovery = new(
        work => { _ = Svc.Framework.RunOnTick(work); },
        exception => Svc.Log.Warning(exception, "Could not finish cancelling a North Horn carrot route."));
    private Vector3? pendingNudge;
    private bool northMountPrepared;
    private DateTime? navigationWaitSince;
    private uint? northNavigationNode;
    private int approachViaIndex;
    private Vector3? projectedApproachVia;
    private bool recoveredWrongFloor;
    private DateTime nextNorthRequest;
    private DateTime nudgeUntil;
    private int shortPathRequests;
    private bool resumeAfterDeath;
    private const string DeathPauseReason = "wayne-carrot-death";
    private const string CombatPauseReason = "wayne-carrot-self-defense";
    private AiType? defenseAi;
    private bool defenseRotationStarted;
    private long nextDefenseTick;
    private sealed record CombatRouteSnapshot(List<PathfinderStep> Steps, int Index, IPathfinder Pathfinder, uint Node);
    private CombatRouteSnapshot? combatRoute;
    private uint? resumeWithoutTransitNode;
    private long? combatEndedAt;

    public bool IsCombatDefenseRunning => IsPaused && PauseReason == CombatPauseReason;

    public bool IsNavigationRecoveryRunning => navigationRecovery.IsDraining;

    protected override void OnStarted()
    {
        navigationRecovery.ResetFailure();
        combatRoute = null;
        resumeWithoutTransitNode = null;
        combatEndedAt = null;
    }

    public override void Update()
    {
        if (navigationRecovery.HasFailed && (IsRunning || IsPaused))
        {
            resumeAfterDeath = false;
            ReleaseCombatDefense();
            Svc.Log.Warning("Carrot Hunt stopped because vnavmesh cancellation failed; check vnavmesh before restarting.");
            Stop();
            return;
        }
        if (ZoneData.IsInNorthHorn())
        {
            if (Svc.Objects.LocalPlayer?.IsDead == true)
            {
                PauseForDeath();
                return;
            }
            ResumeAfterDeathIfReady();
            if (IsRunning && (Plugin.Chain.IsRunning || (stepIndex < Steps.Count && CurrentStep.Type != PathfinderStepType.WalkToNode)))
                northWatch.RestartProgress();
        }
        if (HandleCombatDefense()) return;
        StuckJumpRecovery.SetCarrotNavigation(IsRunning && ZoneData.IsInNorthHorn());
        base.Update();
    }

    // Both the hunter tick and the automator's death cleanup must preserve the same pause.
    public bool PauseForDeath()
    {
        if (!ZoneData.IsInNorthHorn()) return false;
        if (TryChangePauseReason(CombatPauseReason, DeathPauseReason))
        {
            ReleaseCombatDefense();
            combatRoute = null;
            resumeWithoutTransitNode = null;
            resumeAfterDeath = true;
            return true;
        }
        if (IsPaused && PauseReason == DeathPauseReason)
        {
            resumeAfterDeath = true;
            return true;
        }
        if (!IsRunning || !Pause(DeathPauseReason)) return false;
        resumeAfterDeath = true;
        return true;
    }

    private void ResumeAfterDeathIfReady()
    {
        if (!resumeAfterDeath) return;
        if (!IsPaused || PauseReason != DeathPauseReason)
        {
            resumeAfterDeath = false;
            return;
        }
        if (Svc.Objects.LocalPlayer is not { IsDead: false } ||
            Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas] ||
            Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51])
            return;

        resumeAfterDeath = false;
        Resume(); // Replan only unfinished pads from the actual resurrection/Return position.
    }

    private bool HandleCombatDefense()
    {
        if (!ZoneData.IsInNorthHorn())
        {
            ReleaseCombatDefense();
            return false;
        }
        var inCombat = Svc.Condition[ConditionFlag.InCombat];
        if (IsRunning && inCombat)
        {
            // Pause aborts only this hunt's travel/interaction chains and
            // retains unfinished pads. Navigation stays owned by CarrotsModule.
            var saved = ActiveNodeId is { } node && pathfinder?.State == PathfinderState.PathfindingDone
                && !IsNodeInteractionPending
                ? new CombatRouteSnapshot(Steps.ToList(), stepIndex, pathfinder, node) : null;
            if (!Pause(CombatPauseReason)) return false;
            combatRoute = saved;
        }
        if (!IsCombatDefenseRunning)
        {
            combatRoute = null;
            ReleaseCombatDefense();
            return false;
        }
        if (inCombat)
        {
            if (!navigationRecovery.IsDraining) UpdateCombatDefense();
            return true;
        }
        ReleaseCombatDefense();
        if (navigationRecovery.IsDraining) return true;
        var savedRoute = combatRoute;
        if (Resume() && savedRoute != null)
        {
            // Retain the original node and remaining order. Start()/Pause()
            // cleared the generic transit cache, so do not teleport again for
            // the walking leg that was already in progress.
            Steps = savedRoute.Steps;
            stepIndex = savedRoute.Index;
            pathfinder = savedRoute.Pathfinder;
            resumeWithoutTransitNode = savedRoute.Node;
            combatEndedAt = Environment.TickCount64;
            Svc.Log.Info($"Carrot hunt: continuing the original route at node {savedRoute.Node} after combat.");
        }
        return false;
    }

    protected virtual void UpdateCombatDefense()
    {
        var now = Environment.TickCount64;
        if (now < nextDefenseTick) return;
        nextDefenseTick = now + 500;
        var player = Svc.Objects.LocalPlayer;
        if (player == null || player.IsDead) return;
        var attacker = CarrotCombatTargets.FindAttacker(
            player.GameObjectId, player.Position, TargetHelper.Enemies, Svc.Targets.Target?.GameObjectId);
        if (attacker == null) return;
        Svc.Targets.Target = attacker;
        Actions.TryUnmount();
        if (defenseAi == null && m.TryGetModule<AutomatorModule>(out var automator)
            && automator?.Config.ShouldToggleAiProvider == true)
        {
            var provider = automator.Config.AiProvider;
            var internalName = provider == AiType.BMR ? "BossModReborn" : "BossMod";
            if (Svc.PluginInterface.InstalledPlugins.Any(plugin => plugin.IsLoaded && plugin.InternalName == internalName))
            {
                provider.On();
                defenseAi = provider;
            }
        }
        if (PromeRotationController.IsLoaded && !PromeRotationController.IsRunning())
        {
            PromeRotationController.StartWithoutAutoPull();
            defenseRotationStarted = true;
        }
    }

    public virtual void ReleaseCombatDefense()
    {
        nextDefenseTick = 0;
        if (defenseRotationStarted)
        {
            defenseRotationStarted = false;
            PromeRotationController.Stop();
        }
        if (defenseAi is { } provider)
        {
            defenseAi = null;
            provider.Off();
        }
    }

    protected override void OnNodeNavigationReset()
    {
        ReleaseCombatDefense();
        if (ZoneData.IsInNorthHorn() || northNavigationNode != null)
        {
            try
            {
                if (m.TryGetIPCSubscriber<Ocelot.IPC.VNavmesh>(out var navigation) && navigation != null)
                {
                    AggroAvoidanceNavigation.Stop(navigation);
                    navigationRecovery.Stop(navigation);
                }
            }
            catch (Exception exception)
            {
                Svc.Log.Warning(exception, "Could not cancel a North Horn carrot route during cleanup.");
            }
        }
        pendingNudge = null;
        northMountPrepared = false;
        navigationWaitSince = null;
        northNavigationNode = null;
        approachViaIndex = 0;
        projectedApproachVia = null;
        recoveredWrongFloor = false;
        shortPathRequests = 0;
        nextNorthRequest = DateTime.MinValue;
        nudgeUntil = DateTime.MinValue;
        northWatch.Reset();
        travelProgress?.Reset();
        StuckJumpRecovery.SetCarrotNavigation(false);
    }

    protected override bool? HandleNodeTravel(uint nodeId, Vector3 expectedPosition, Vector3 destination)
    {
        if (!ZoneData.IsInNorthHorn()) return null;
        if (northNavigationNode != nodeId)
        {
            OnNodeNavigationReset();
            northNavigationNode = nodeId;
            approachViaIndex = NorthHornCarrotRoute.InitialApproachIndex(nodeId, expectedPosition, Player.Position);
        }
        StuckJumpRecovery.SetCarrotNavigation(true);
        var now = DateTime.UtcNow;
        if (navigationRecovery.IsDraining || !vnav.IsReady())
        {
            navigationWaitSince ??= now;
            return false;
        }
        if (navigationWaitSince is { } waitedFrom)
        {
            northWatch.DelayBy(now - waitedFrom);
            navigationWaitSince = null;
        }
        var target = destination;
        if (NorthHornCarrotRoute.TryApproachVia(nodeId, expectedPosition, approachViaIndex, out var via))
        {
            if (projectedApproachVia == null)
            {
                // A rounded map coordinate supplies X/Z, not the height of the
                // doorway. Resolve its local floor without snapping far away.
                var floor = vnav.FindPointOnFloor(via + new Vector3(0, 8f, 0), false, 1.5f);
                projectedApproachVia = floor.HasValue
                    && Vector2.Distance(new(floor.Value.X, floor.Value.Z), new(via.X, via.Z)) <= 1.5f
                    && MathF.Abs(floor.Value.Y - via.Y) <= 4f ? floor.Value : via;
            }
            target = projectedApproachVia.Value;
            if (NorthHornCarrotRoute.HasReachedApproach(Player.Position, target, approachViaIndex))
            {
                approachViaIndex++;
                projectedApproachVia = null;
                pendingNudge = null;
                nudgeUntil = DateTime.MinValue;
                northWatch.Reset();
                StopNorthMovement();
                shortPathRequests = 0;
                nextNorthRequest = DateTime.MinValue;
                // Drain the previous path before requesting the next leg. Do
                // not submit the carrot destination in the checkpoint frame.
                return false;
            }
        }

        if (states.GetState() == State.InCombat || Svc.Objects.LocalPlayer?.IsCasting == true)
        {
            northWatch.RestartProgress(now);
            return false;
        }
        if (pendingNudge is { } nudge)
        {
            pendingNudge = null;
            AggroAvoidanceNavigation.PathfindAndMoveToUnmodified(vnav, nudge, false);
            nudgeUntil = now.AddSeconds(3);
            nextNorthRequest = nudgeUntil;
            return false;
        }
        if (now < nudgeUntil) { travelProgress.Reset(); return false; }
        bool pathfinding = vnav.IsPathfinding();
        bool moving = NavigationActivityState.IsActive(vnav.IsRunning(), vnav.IsSimpleMoveInProgress(), pathfinding);
        if (pathfinding)
        {
            northWatch.RestartProgress(now);
            travelProgress.Reset();
            return false;
        }
        if (travelProgress.Observe(Player.Position, moving)) northWatch.RestartProgress(now);
        var watchKey = (long)nodeId + (target == destination ? 0L : (long)(approachViaIndex + 1) << 32);
        var recovery = northWatch.Tick(watchKey, Vector3.Distance(Player.Position, target), now);
        if (recovery == CarrotWalkStuckWatch.Action.GiveUp)
        {
            StopNorthMovement();
            return SkipCurrentNode("North Horn carrot stayed unreachable after bounded recovery; continuing the tour");
        }
        if (recovery == CarrotWalkStuckWatch.Action.Nudge)
        {
            var sideways = NorthHornCarrotRoute.LateralNudge(Player.Position, target);
            var floor = vnav.FindPointOnFloor(sideways, false, 2f);
            StopNorthMovement();
            if (floor.HasValue && MathF.Abs(floor.Value.Y - Player.Position.Y) <= 6f)
                pendingNudge = floor.Value;
            nudgeUntil = now.AddSeconds(3);
            shortPathRequests = 0;
            nextNorthRequest = nudgeUntil;
            Svc.Log.Info($"Carrot hunt: lateral recovery for North Horn node {nodeId}.");
            return false;
        }
        if (recovery == CarrotWalkStuckWatch.Action.Repath)
        {
            StopNorthMovement();
            shortPathRequests = 0;
            nextNorthRequest = DateTime.MinValue;
            if (MathF.Abs(Player.Position.Y - destination.Y) > 6f && !recoveredWrongFloor)
            {
                recoveredWrongFloor = true;
                if (TryInsertForcedRecovery(nodeId, expectedPosition))
                {
                    northWatch.RestartProgress(now);
                    return false;
                }
            }
            Svc.Log.Info($"Carrot hunt: recalculating the North Horn segment to node {nodeId}.");
        }

        if (!navigationRecovery.IsDraining && !moving
            && now >= nextNorthRequest && shortPathRequests < 3)
        {
            // The opt-in handler bypasses the legacy handler below, so keep its mount-before-move gate.
            if (!northMountPrepared)
            {
                northMountPrepared = true;
                if (ShouldMountForTravel())
                {
                    northWatch.RestartProgress(now);
                    StepProcessor.SubmitFront(ChainHelper.MountChain());
                    return false;
                }
            }
            // Use vnavmesh's complete path query; do not replace it with raw monster-avoidance arcs.
            // This is scoped to North Horn Carrot Hunt; the other modes keep their original routing.
            var accepted = AggroAvoidanceNavigation.PathfindAndMoveToUnmodified(vnav, target, false);
            shortPathRequests++;
            nextNorthRequest = now.AddSeconds(2);
            Svc.Log.Info($"Carrot hunt: North Horn node {nodeId}, path request {shortPathRequests}, accepted={accepted}.");
        }
        return false;
    }

    private void StopNorthMovement()
    {
        var navigation = vnav;
        AggroAvoidanceNavigation.Stop(navigation);
        navigationRecovery.Stop(navigation);
    }

    protected override bool ShouldUseInitialTransit(uint nodeId) =>
        ZoneData.IsInNorthHorn() && resumeWithoutTransitNode == nodeId ? false : base.ShouldUseInitialTransit(nodeId);

    protected override void OnNodeVisited(uint nodeId)
    {
        if (resumeWithoutTransitNode == nodeId) resumeWithoutTransitNode = null;
        base.OnNodeVisited(nodeId);
    }

    protected override bool CanMountForTravel()
    {
        if (ZoneData.IsInNorthHorn() && combatEndedAt.HasValue
            && TryGetDestinationForCurrentStep(out var destination)
            && CarrotTravelProgress.DelayRemount(combatEndedAt, Environment.TickCount64, Vector3.Distance(Player.Position, destination)))
            return false;
        return base.CanMountForTravel();
    }

    protected override bool OnTransitFailure(string reason)
    {
        if (!ZoneData.IsInNorthHorn()) return false;
        var nodeIndex = Steps.FindIndex(stepIndex, step => step.Type == PathfinderStepType.WalkToNode);
        if (nodeIndex < 0) return false;
        stepIndex = nodeIndex;
        StopNorthMovement();
        return SkipCurrentNode("carrot transit failed: " + reason);
    }

    protected override IEnumerable<IGameObject> GetValidObjects()
    {
        return Svc.Objects
            .Where(o => o is
            {
                ObjectKind: ObjectKind.EventObj,
                BaseId: (uint)OccultObjectType.Carrot,
                IsDead: false,
            } && o.IsValid());
    }

    protected override bool TryGetDestinationForCurrentStep(out Vector3 destination)
    {
        if (pathfinder?.TryGetNodePosition(CurrentStep.NodeId, out destination) == true)
        {
            return true;
        }

        return knownNodePositions.TryGetValue(CurrentStep.NodeId, out destination);
    }

    protected override IPathfinder CreatePathfinder()
    {
        RefreshKnownNodePositions(warnWhenEmpty: true);
        return new Pathfinder(
            new Dictionary<uint, Vector3>(knownNodePositions),
            module.PluginConfig.PathfinderConfig.ReturnCost,
            module.PluginConfig.PathfinderConfig.TeleportCost,
            northHorn: ZoneData.IsInNorthHorn());
    }

    protected override unsafe Func<Chain> GetInteractionChain(
        uint nodeId,
        Vector3 expectedPosition,
        ulong gameObjectId,
        Action<HuntInteractionOutcome> complete)
    {
        return () =>
        {
            var outcome = HuntInteractionOutcome.None;
            var north = ZoneData.IsInNorthHorn();
            var itemUse = new CarrotItemUseGate();
            var existingChestIds = new HashSet<ulong>();
            ulong spawnedChestId = 0;
            var chestInteractionAttempts = 0;
            var lastChestInteractionAt = long.MinValue;
            var lastUnmountAttemptAt = Environment.TickCount64 - 1000;
            var chain = Chain.Create($"Carrot.Interact({nodeId})")
                .Then(_ =>
                {
                    var target = ResolveCarrot(expectedPosition, gameObjectId);
                    if (target == null)
                    {
                        outcome = HuntInteractionOutcome.TargetGone;
                    }
                    else if (Player.DistanceTo(target) > DISTANCE_TO_NODE_TO_USE + 0.75f)
                    {
                        outcome = HuntInteractionOutcome.OutOfRange;
                    }
                    else if (CarrotScoutPolicy.ShouldSkipSpot(module.Config.ShouldScoutWithoutCarrots, Items.FortuneCarrot.Count()))
                    {
                        // Scouting: the spot was reached; it needs a carrot we do not have.
                        Svc.Log.Info($"Carrot scout reached spot {nodeId} without a Fortune Carrot; moving on.");
                        outcome = HuntInteractionOutcome.Succeeded;
                    }
                })
                .BreakIf(() => outcome != HuntInteractionOutcome.None)
                .Then(new TaskManagerTask((Func<bool?>)(() =>
                {
                    if (!Player.Mounted)
                    {
                        return true;
                    }

                    var now = Environment.TickCount64;
                    if (now - lastUnmountAttemptAt >= 1000)
                    {
                        Actions.TryUnmount();
                        lastUnmountAttemptAt = now;
                    }

                    return false;
                }), new TaskManagerConfiguration
                {
                    TimeLimitMS = 8000,
                    AbortOnTimeout = true,
                    OnTaskTimeout = (TaskManagerTask _, ref long _) =>
                        outcome = HuntInteractionOutcome.Failed,
                }))
                .BreakIf(() => Items.FortuneCarrot.Count() <= 0)
                .Then(_ => existingChestIds = GetBunnyChests()
                    .Where(chest => chest.IsValid() && chest.IsTargetable)
                    .Select(chest => chest.GameObjectId)
                    .ToHashSet())
                .Then(new TaskManagerTask((Func<bool?>)(() =>
                {
                    if (!north) { Items.FortuneCarrot.Use(); return true; }
                    if (!Items.FortuneCarrot.TryCount(out var count)) return false;
                    var result = itemUse.Tick(count, CarrotItemActions.ItemCastStarted,
                        CarrotItemActions.Ready, Environment.TickCount64,
                        () =>
                        {
                            Svc.Log.Info($"Carrot hunt: Fortune Carrot attempt {itemUse.Attempts} at node {nodeId}.");
                            return CarrotItemActions.TryUse();
                        });
                    if (result == CarrotItemUseGate.Result.Confirmed) return true;
                    if (result is CarrotItemUseGate.Result.Failed or CarrotItemUseGate.Result.NoItem)
                    {
                        outcome = HuntInteractionOutcome.Failed;
                        Svc.Log.Warning($"Carrot hunt: Fortune Carrot did not start after {itemUse.Attempts} attempts at node {nodeId}.");
                        return null;
                    }
                    return false;
                }), new TaskManagerConfiguration
                {
                    TimeLimitMS = 12000,
                    AbortOnTimeout = true,
                    OnTaskTimeout = (TaskManagerTask _, ref long _) => outcome = HuntInteractionOutcome.Failed,
                }))
                .ConditionalThen(_ => !north, _ => Chain.Create("Carrot.LegacyCastWait").WaitToCast())
                .Then(new TaskManagerTask(() => !north || Svc.Objects.LocalPlayer?.IsCasting != true,
                    new TaskManagerConfiguration
                    {
                        TimeLimitMS = 8000,
                        AbortOnTimeout = true,
                        OnTaskTimeout = (TaskManagerTask _, ref long _) => outcome = HuntInteractionOutcome.Failed,
                    }))
                .Then(new TaskManagerTask(() =>
                {
                    var chest = GetBunnyChests()
                        .Where(candidate => !existingChestIds.Contains(candidate.GameObjectId)
                                            && candidate.IsValid()
                                            && candidate.IsTargetable
                                            && Vector3.DistanceSquared(candidate.Position, expectedPosition)
                                            <= BunnyChestSearchRadius * BunnyChestSearchRadius)
                        .OrderBy(candidate => Vector3.DistanceSquared(candidate.Position, expectedPosition))
                        .FirstOrDefault();
                    if (chest == null)
                    {
                        return false;
                    }

                    spawnedChestId = chest.GameObjectId;
                    return true;
                }, new TaskManagerConfiguration
                {
                    TimeLimitMS = BunnyChestSpawnTimeoutMs,
                    AbortOnTimeout = true,
                    OnTaskTimeout = (TaskManagerTask _, ref long _) =>
                        outcome = HuntInteractionOutcome.Failed,
                }))
                .Then(new TaskManagerTask((Func<bool?>)(() =>
                {
                    var chest = GetBunnyChests()
                        .FirstOrDefault(candidate => candidate.GameObjectId == spawnedChestId
                                                     && candidate.IsValid());
                    if (chest == null)
                    {
                        return false;
                    }

                    if (Player.DistanceTo(chest) <= DISTANCE_TO_NODE_TO_USE + 0.75f)
                    {
                        if (vnav.IsRunning())
                        {
                            vnav.Stop();
                        }

                        return true;
                    }

                    if (!vnav.IsRunning())
                    {
                        AggroAvoidanceNavigation.PathfindAndMoveTo(vnav, chest.Position, false);
                    }

                    return false;
                }), new TaskManagerConfiguration
                {
                    TimeLimitMS = BunnyChestApproachTimeoutMs,
                    AbortOnTimeout = true,
                    OnTaskTimeout = (TaskManagerTask _, ref long _) =>
                    {
                        if (vnav.IsRunning())
                        {
                            vnav.Stop();
                        }

                        outcome = HuntInteractionOutcome.Failed;
                    },
                }))
                .Then(new TaskManagerTask((Func<bool?>)(() =>
                {
                    if (Svc.Objects.LocalPlayer?.IsCasting == true)
                    {
                        return true;
                    }

                    var chest = GetBunnyChests()
                        .FirstOrDefault(candidate => candidate.GameObjectId == spawnedChestId);
                    if (chest == null
                        || !chest.IsValid()
                        || !chest.IsTargetable
                        || chest.Address == nint.Zero)
                    {
                        if (chestInteractionAttempts > 0)
                        {
                            outcome = HuntInteractionOutcome.Succeeded;
                            return null;
                        }

                        return false;
                    }

                    var now = Environment.TickCount64;
                    if (chestInteractionAttempts > 0 && now - lastChestInteractionAt < 1000)
                    {
                        return false;
                    }

                    if (chestInteractionAttempts >= 3)
                    {
                        outcome = HuntInteractionOutcome.Failed;
                        return null;
                    }

                    Svc.Targets.Target = chest;

                    var gameObject = (GameObject*)(void*)chest.Address;
                    var targetSystem = TargetSystem.Instance();
                    if (targetSystem == null)
                    {
                        return false;
                    }

                    targetSystem->InteractWithObject(gameObject);
                    chestInteractionAttempts++;
                    lastChestInteractionAt = now;
                    return Svc.Objects.LocalPlayer?.IsCasting == true;
                }), new TaskManagerConfiguration
                {
                    TimeLimitMS = BunnyChestInteractionTimeoutMs,
                    AbortOnTimeout = true,
                    OnTaskTimeout = (TaskManagerTask _, ref long _) =>
                        outcome = HuntInteractionOutcome.Failed,
                }))
                .WaitToCast()
                .Then(_ => outcome = HuntInteractionOutcome.Succeeded)
                .OnFinally(() =>
                {
                    if (vnav.IsRunning())
                    {
                        vnav.Stop();
                    }

                    complete(
                        outcome == HuntInteractionOutcome.None
                            ? HuntInteractionOutcome.Failed
                            : outcome);
                });

            return chain;
        };
    }

    private IGameObject? ResolveCarrot(Vector3 expectedPosition, ulong gameObjectId)
    {
        var candidates = GetValidObjects()
            .Where(candidate => Vector3.DistanceSquared(candidate.Position, expectedPosition) <= 25f)
            .ToList();
        return candidates.FirstOrDefault(candidate => candidate.GameObjectId == gameObjectId)
               ?? candidates.OrderBy(candidate => Vector3.DistanceSquared(candidate.Position, expectedPosition)).FirstOrDefault();
    }

    protected override List<uint> GetValidNodes(int max)
    {
        RefreshKnownNodePositions(warnWhenEmpty: true);
        if (ZoneData.IsInSouthHorn())
        {
            return CarrotData.Data
                .Where(node => node.Level <= max)
                .Select(node => node.Id)
                .ToList();
        }

        var nodes = pathfinder?.KnownNodeIds.ToHashSet() ?? [];
        nodes.UnionWith(knownNodePositions.Keys);
        if (nodes.Count > 0)
        {
            Svc.Log.Info($"Using {nodes.Count} verified North Horn carrot positions from precomputed/runtime data.");
        }

        return nodes.ToList();
    }

    protected override bool ShouldRepeatAfterCompletion()
    {
        return module.Config.RepeatCarrotHunt && Items.FortuneCarrot.Count() > 0;
    }

    protected override bool ShouldStopEarly()
    {
        return CarrotScoutPolicy.ShouldStopForNoCarrots(module.Config.ShouldScoutWithoutCarrots, Items.FortuneCarrot.Count());
    }

    public void ObserveRuntimeNodes()
    {
        RefreshKnownNodePositions(warnWhenEmpty: false);
    }

    private void RefreshKnownNodePositions(bool warnWhenEmpty)
    {
        var territory = Svc.ClientState.TerritoryType;
        if (nodeTerritory != territory)
        {
            knownNodePositions.Clear();
            nodeTerritory = territory;
            runtimeNodesLoaded = false;
            missingNorthHornNodeWarningShown = false;
        }

        if (ZoneData.IsInSouthHorn())
        {
            foreach (var node in CarrotData.Data)
            {
                knownNodePositions[node.Id] = node.Position;
            }

            return;
        }

        if (!ZoneData.IsInNorthHorn())
        {
            return;
        }

        if (!runtimeNodesLoaded)
        {
            foreach (var (nodeId, position) in NorthHornCarrotRoute.Merge(RuntimeNodeStore.Load("carrot", territory)))
            {
                knownNodePositions[nodeId] = position;
            }

            runtimeNodesLoaded = true;
        }

        var addedNode = false;
        foreach (var obj in GetValidObjects())
        {
            var nodeId = NorthHornCarrotRoute.NodeId(obj.Position);
            if (NorthHornCarrotRoute.BakedPositions.ContainsKey(nodeId)) continue;
            if (knownNodePositions.TryGetValue(nodeId, out var knownPosition)
                && Vector3.DistanceSquared(knownPosition, obj.Position) > 0.25f)
            {
                Svc.Log.Error($"Runtime carrot node ID collision at {obj.Position}; keeping the first observed position {knownPosition}.");
                continue;
            }

            if (knownNodePositions.TryAdd(nodeId, obj.Position))
            {
                addedNode = true;
            }
        }

        if (addedNode)
        {
            try
            {
                RuntimeNodeStore.Save("carrot", territory, knownNodePositions);
                Svc.Log.Info($"Saved {knownNodePositions.Count} verified North Horn carrot positions to the runtime cache.");
            }
            catch (Exception exception)
            {
                Svc.Log.Warning(exception, "Failed to save the North Horn carrot runtime-node cache.");
            }
        }

        if (warnWhenEmpty && knownNodePositions.Count == 0 && !missingNorthHornNodeWarningShown)
        {
            missingNorthHornNodeWarningShown = true;
            const string message =
                "[BOCCHI] 北岛尚无可信胡萝卜坐标。请先在野外靠近并看到胡萝卜节点，让插件采集缓存后再启动自动路线。";
            Svc.Log.Warning(message);
            Svc.Chat.Print(message);
        }
    }

    private IEnumerable<IEventObj> GetBunnyChests()
    {
        return Svc.Objects.OfType<IEventObj>().Where(o => o.BaseId == (uint)OccultObjectType.BunnyChest);
    }
}

public static class CarrotScoutPolicy
{
    public static bool ShouldSkipSpot(bool scoutWithoutCarrots, int carrots)
    {
        return scoutWithoutCarrots && carrots <= 0;
    }

    public static bool ShouldStopForNoCarrots(bool scoutWithoutCarrots, int carrots)
    {
        return !scoutWithoutCarrots && carrots <= 0;
    }
}
