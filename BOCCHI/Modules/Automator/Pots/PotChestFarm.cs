using BOCCHI.Chains;
using BOCCHI.Data;
using BOCCHI.Modules.Treasure;
using BOCCHI.Pathfinding;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Ocelot.IPC;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using BocchiActions = BOCCHI.ActionHelpers.Actions;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace BOCCHI.Modules.Automator.Pots;

public enum PotChestFarmPhase
{
    WaitingForBuff,
    ElixirAtCenter,
    SearchingCandidates,
    OpeningReveal,
    BlindSweep,
}

/// <summary>
/// Collects the coffer a magic pot reveals after its FATE. The pot gives
/// "Cache Me If You Can" (status 1531); the Magical Elixir key item makes it
/// point at the coffer, and each hint narrows the known coffer pads. Opening
/// the coffer can offer a second chance at one of the zone's reroll pads.
/// Ported from upstream BOCCHI 4.2's FarmingPotChestsHandler, without its
/// cloud pad sync, aethernet travel planning and Ninja Hide.
/// </summary>
public sealed class PotChestFarm
{
    public const uint CacheMeStatusId = 1531;

    public const uint MagicalElixirItemId = 2003296;

    public static readonly uint[] RevealCofferBaseIds = [2014741, 2014742, 2014743];

    private const float ChestSearchRadius = 18f;

    private const float RevealSearchRadius = 28f;

    private const float UntargetableRevealRadius = 12f;

    private const float LiveRevealDivertRadius = 80f;

    private const float MountDistance = 30f;

    private const int MaxElixirAttempts = 3;

    private const int MaxHintReadings = 10;


    private static readonly TimeSpan ElixirInterval = TimeSpan.FromSeconds(4);

    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan RevealPhaseTimeout = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(45);

    private static readonly TimeSpan PostBuffGrace = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan RevealSpawnGrace = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan RerollWait = TimeSpan.FromSeconds(12);

    private static readonly TimeSpan ChestSpawnWait = TimeSpan.FromSeconds(45);

    private static readonly TimeSpan FarmTimeout = TimeSpan.FromMinutes(10);

    private readonly AutomatorModule module;

    private readonly PotHintTracker hints;

    private readonly bool includeRerolls;

    private readonly List<Vector3> primaryPads;

    private readonly List<Vector3> rerollPads;

    private readonly List<Vector3> otherCofferSpots;

    private readonly DateTimeOffset startedAt = DateTimeOffset.UtcNow;

    private readonly HashSet<ulong> openedObjects = [];

    private readonly List<Vector3> openedPositions = [];

    private readonly List<IGameObject> reveals = [];

    private readonly List<IGameObject> chests = [];

    private Queue<Vector3> candidates = new();

    // Upstream hides from pot-area packs a little earlier than on hunts.
    private readonly NinjaHideTravel ninjaHide = new("Pots", enterFloor: 18f);

    private List<Vector3> pool = [];

    private Queue<Vector3> blindChests = new();

    private DateTimeOffset phaseStartedAt = DateTimeOffset.UtcNow;

    private DateTimeOffset? lastElixirAt;

    private DateTimeOffset? settledAt;

    private DateTimeOffset? buffLostAt;

    private DateTimeOffset? waitingForSpawnSince;

    private Vector3? elixirHintOrigin;

    private int elixirAttempts;

    private int hintBaseline;

    private int hintsApplied;

    private bool holdingAfterBuffLoss;

    private bool rerollWaitStarted;

    private bool onRerollPool;

    private bool hasOpenedChest;

    private bool defending;
    private bool smart;
    private readonly PotSteering steering = new();
    private readonly PotHuntRecovery recovery = new();
    private bool Recover => module.Config.PotRecoveryBoost && module.Config.FarmPotChests;
    private TimeSpan SearchRemaining(DateTimeOffset now)
    {
        var left = FarmTimeout - (now - startedAt);
        return Recover ? recovery.Remaining(now, left) : left;
    }
    private readonly PotDefense defense = new();
    private PotBonusDefense bonusDefense;
    internal bool IsDefending => defending && !bonusDefense.Muted && !Svc.Condition[ConditionFlag.Mounted];
    private readonly PotDefenseMount defenseMount = new();
    private PotSearchProgress search = new();
    private PotDetourBudget detours = new();
    private PotPassage passage = new();
    private bool passing;
    private Vector3? meshGoal;

    private ulong? openTargetId;

    private DateTimeOffset openStartedAt;

    private bool interactAttempted;
    private DateTimeOffset? missingSince;
    private Vector3 openPosition;

    private Vector3? lastPathDestination;

    private DateTimeOffset lastPathIssuedAt = DateTimeOffset.MinValue;

    private readonly PotPathWatch route = new();
    private readonly PotPadRoute padRoute = new();
    private PotMtrPadWatch? mtrPads;
    private int mtrGeneration;
    private long padSubmissionBaseline;
    private bool RememberPads => smart && module.Config.PotRecoveryBoost && !onRerollPool && !hasOpenedChest;
    private PotSouth1977? southReveal;
    private bool SouthPrimary => PotSouth1977.Applies(TerritoryId, FateId, onRerollPool, hasOpenedChest || HasOpenedChest) && Recover;
    private bool NorthProbe => RememberPads && PotPadMemory.North(TerritoryId, FateId, onRerollPool);
    private Vector3? lastCompassOrigin;
    private bool corridorChecked;
    private bool graceForFate;
    private bool openingInReach;
    private readonly List<Vector3> potPads;
    private readonly HashSet<ulong> failedChests = new();

    public PotChestFarm(AutomatorModule module, PotHintTracker hints, uint fateId, uint territoryId, bool includeRerolls)
    {
        this.module = module;
        this.hints = hints;
        this.includeRerolls = includeRerolls;
        FateId = fateId;
        TerritoryId = territoryId;
        primaryPads = PotZoneData.GetPrimaryPads(fateId).ToList();
        rerollPads = PotZoneData.GetRerollPads(territoryId).ToList();
        potPads = primaryPads.Concat(rerollPads).ToList();
        otherCofferSpots = TreasureLayoutData.Read(territoryId).Select(node => node.Position).ToList();
        Phase = primaryPads.Count > 0 ? PotChestFarmPhase.WaitingForBuff : PotChestFarmPhase.BlindSweep;
        if (Phase == PotChestFarmPhase.BlindSweep)
        {
            blindChests = new Queue<Vector3>(SortByDistance(ActiveBlindPads()));
        }

        Svc.Log.Info($"[Pots] Starting the coffer farm for pot FATE {fateId} ({Phase}).");
    }

    public uint FateId { get; }

    public uint TerritoryId { get; }

    public PotChestFarmPhase Phase { get; private set; }

    public bool IsFinished { get; private set; }

    public string? FinishReason { get; private set; }

    private readonly PotReceipts receipts = new();
    private PotRevealEvidence evidence;
    private bool revealLogged;
    internal bool UnopenedReveal => evidence.Pending;
    internal bool ArrivedEarly { get; init; }
    internal bool TriedBonus => onRerollPool && HasOpenedChest;
    internal bool OpenedBonus => receipts.Count >= 2;
    internal bool MissedReward { get; private set; }
    public bool HasOpenedChest => receipts.Count > 0;

    private void RecordOpened(ulong id)
    {
        if (!receipts.Accept(id, interactAttempted && openTargetId == id)) return;
        recovery.Resolved();
        evidence.Resolved();
        if (receipts.Count == 1 && openPosition is { } opened)
            foreach (var pad in primaryPads)
                if (PotTreasureFilter.Distance2D(pad, opened) <= PotApproach.Reach)
                    module.PotFailures.Reached(FateId, pad);
        module.CountPot(DateTimeOffset.UtcNow, this, true, "coffer opened");
        Svc.Log.Debug($"[Pots] Confirmed coffer #{receipts.Count}, object={id}.");
    }

    public int RemainingCandidates => Phase == PotChestFarmPhase.BlindSweep ? blindChests.Count : candidates.Count;

    public static bool HasCacheMe()
    {
        return Svc.Objects.LocalPlayer?.StatusList.Any(status => status.StatusId == CacheMeStatusId) == true;
    }

    public void Update(NavigationClient vnav)
    {
        if (IsFinished)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (Svc.ClientState.TerritoryType != TerritoryId || now - startedAt > FarmTimeout)
        {
            Finish(vnav, Svc.ClientState.TerritoryType != TerritoryId ? "left the zone" : "farm timed out");
            return;
        }

        if (mtrPads != null && (vnav.Mapping == null || vnav.Generation != mtrGeneration || !Recover))
            mtrPads = null;
        var player = Svc.Objects.LocalPlayer;
        if (player == null || player.IsDead || Svc.Condition[ConditionFlag.BetweenAreas])
        {
            mtrPads?.Pause();
            bonusCorridor?.Forget();
            if (onRerollPool && (Recover || bonusDefense.Muted)) ReleaseSelfDefense();
            if (smart)
            {
                StopMoving(vnav, blocked: true);
                steering.Reset();
                padRoute.Reset();
                route.Reset();
                smart = false;
            }
            return;
        }

        var enabled = module.Config.FarmPotChests && module.Config.PotSmartAvoidance && AggroAvoidanceNavigation.SmartAvailable;
        if (enabled != smart)
        {
            bonusCorridor?.Forget();
            if (lastPathDestination.HasValue) StopMoving(vnav, blocked: true);
            steering.Reset();
            padRoute.Reset();
            route.Reset();
            detours = new PotDetourBudget();
            passage = new PotPassage();
            passing = false;
            smart = enabled;
        }

        evidence.Observe(hints.OwnReveal, TerritoryId, startedAt, now);
        if (UpdateSelfDefense(vnav))
        {
            mtrPads?.Pause();
            return;
        }

        if (Recover)
        {
            if (Phase != PotChestFarmPhase.WaitingForBuff &&
                recovery.Observe(hints.OwnReveal, TerritoryId, startedAt, now) && !openTargetId.HasValue)
            {
                // A personal reveal can arrive while vnavmesh is still following a stale pad.
                if (lastPathDestination.HasValue) StopMoving(vnav, blocked: true);
                directionCheck.End();
                if (Phase != PotChestFarmPhase.BlindSweep)
                    SetPhase(PotChestFarmPhase.OpeningReveal);
            }
            if (recovery.BonusExpired(now, openTargetId.HasValue))
            {
                Finish(vnav, "second-chance search timed out");
                return;
            }
        }
        RefreshObjects(now);
        if (openTargetId.HasValue)
        {
            var visible = GetOpenTarget() != null;
            if (PotApproach.WaitForTarget(visible, now, ref missingSince))
                return;
            if (!visible && interactAttempted)
            {
                // Resolve this chest before considering a different nearby object.
                var buff = HasCacheMe();
                if (buff && Phase != PotChestFarmPhase.BlindSweep)
                {
                    FinishReveal(vnav, opened: true);
                    return;
                }
                MarkOpenedTarget();
                hasOpenedChest = true;
                ClearOpenTarget();
                if (!buff)
                    holdingAfterBuffLoss = true;
                else if (blindChests.Count > 0)
                    blindChests.Dequeue();
                return;
            }
            if (!visible)
                ClearOpenTarget();
        }

        if (Phase != PotChestFarmPhase.WaitingForBuff && !HasCacheMe())
        {
            if (!TryFinishRevealAfterBuff(vnav, now))
            {
                Finish(vnav, hasOpenedChest ? "coffer opened" : "Cache Me If You Can ended");
            }

            return;
        }

        buffLostAt = null;
        if (holdingAfterBuffLoss)
        {
            holdingAfterBuffLoss = false;
            rerollWaitStarted = false;
            Svc.Log.Info("[Pots] Cache Me If You Can came back after the coffer; looking for the second chance.");
            ResumeSearchOrBlind(vnav);
            return;
        }

        switch (Phase)
        {
            case PotChestFarmPhase.WaitingForBuff:
                HandleWaitingForBuff(vnav, now);
                break;
            case PotChestFarmPhase.ElixirAtCenter:
                HandleElixirAtCenter(vnav, now);
                break;
            case PotChestFarmPhase.SearchingCandidates:
                HandleSearchingCandidates(vnav, now);
                break;
            case PotChestFarmPhase.OpeningReveal:
                HandleOpeningReveal(vnav, now);
                break;
            case PotChestFarmPhase.BlindSweep:
                HandleBlindSweep(vnav, now);
                break;
        }
    }

    public void Stop(NavigationClient? vnav, string reason)
    {
        Finish(vnav, reason);
    }

    private void Finish(NavigationClient? vnav, string reason)
    {
        if (IsFinished)
        {
            return;
        }

        IsFinished = true;
        FinishReason = reason;
        if (evidence.Pending && reason is "farm timed out" or "second-chance search timed out")
            LogRevealTimeout(DateTimeOffset.UtcNow);
        steering.Reset();
        padRoute.Reset();
        ninjaHide.Finish();
        hints.Disarm();
        StopMoving(vnav);
        ReleaseSelfDefense();
        if (module.Config.PotStatistics)
            Svc.Log.Debug($"[Pots] Hunt summary: zone={TerritoryId}, island={module.Islands.Current.Server}, opened={HasOpenedChest}, early={ArrivedEarly}, bonusAttempt={TriedBonus}, bonusOpened={OpenedBonus}, duration={(DateTimeOffset.UtcNow - startedAt).TotalSeconds:F0}s, hints={hintsApplied}.");
        Svc.Log.Info($"[Pots] Coffer farm for pot FATE {FateId} finished: {reason}.");
    }

    private void SetPhase(PotChestFarmPhase phase)
    {
        if (Phase != phase)
        {
            mtrPads?.Pause();
            Svc.Log.Info($"[Pots] {Phase} -> {phase}");
        }

        Phase = phase;
        phaseStartedAt = DateTimeOffset.UtcNow;
    }

    // ---- Combat -------------------------------------------------------------

    private static unsafe bool PassingThroughFate(uint potFate)
    {
        var manager = FFXIVClientStructs.FFXIV.Client.Game.Fate.FateManager.Instance();
        var current = manager == null ? 0u : (uint)manager->GetCurrentFateId();
        return PotApproach.CrossesOtherFate(current, potFate, HasCacheMe());
    }

    private bool UpdateSelfDefense(NavigationClient vnav)
    {
        var combat = Svc.Condition[ConditionFlag.InCombat];
        if (!combat || PassingThroughFate(FateId))
        {
            if (!combat && defending && PotBonusDefense.CanWait(onRerollPool, Recover,
                    openTargetId.HasValue, recovery.Unresolved, Phase))
            {
                var muted = bonusDefense.Muted;
                var now = DateTimeOffset.UtcNow;
                var freshReveal = hints.OwnReveal is { } own && own.Territory == TerritoryId &&
                    own.At >= startedAt && now - own.At < TimeSpan.FromSeconds(1);
                if (!freshReveal && bonusDefense.WaitingForPeace(Environment.TickCount64, SearchRemaining(now)))
                {
                    if (!muted)
                    {
                        PromeRotationController.Stop();
                        module.SetAiProviderEnabled(false);
                    }
                    return true;
                }
            }
            ReleaseSelfDefense();
            return false;
        }

        var player = Svc.Objects.LocalPlayer!;
        if (!defending)
        {
            bonusCorridor?.Forget();
            defending = true;
            steering.Reset();
            padRoute.Reset();
            StopMoving(vnav, blocked: true);
            module.SetAiProviderEnabled(true);
            Svc.Log.Info("[Pots] Attacked during the coffer farm; starting defense.");
        }

        var mounted = Svc.Condition[ConditionFlag.Mounted];
        if (defenseMount.Request(mounted, Environment.TickCount64))
        {
            BocchiActions.TryUnmount();
            Svc.Log.Debug("[Pots] Requested combat dismount; waiting for confirmation.");
        }
        if (mounted)
            return true;

        if (module.Config.PotDefense && module.Config.DirectRsrControl && module.Config.FarmPotChests)
            defense.Update(module.Config);

        if (bonusDefense.Muted)
        {
            if (!bonusDefense.Resume(Environment.TickCount64)) return true;
            module.SetAiProviderEnabled(true);
        }

        if (EzThrottler.Throttle("Pots.SelfDefense", 1000))
        {
            var attacker = TargetHelper.Enemies.FirstOrDefault(enemy => enemy.IsTargetable && !enemy.IsDead && enemy.TargetObjectId == player.GameObjectId);
            if (attacker != null
                && (Svc.Targets.Target is not IBattleNpc { IsDead: false, IsTargetable: true } current
                    || current.TargetObjectId != player.GameObjectId))
            {
                Svc.Targets.Target = attacker;
            }

            if (!module.Config.DirectRsrControl && !PromeRotationController.IsRunning())
            {
                PromeRotationController.StartWithoutAutoPull();
            }
        }

        return true;
    }

    private void ReleaseSelfDefense()
    {
        if (!defending)
        {
            return;
        }

        defending = false;
        defense.Reset();
        defenseMount.Request(false, 0);
        detours = new PotDetourBudget();
        passage = new PotPassage();
        passing = false;
        settledAt = null;
        Svc.Log.Debug("[Pots] Defense ended; resume from current position.");
        if (!bonusDefense.Muted)
        {
            PromeRotationController.Stop();
            module.SetAiProviderEnabled(false);
        }
        bonusDefense = default;
        route.Reset();
    }

    // ---- Phases -------------------------------------------------------------

    private void HandleWaitingForBuff(NavigationClient vnav, DateTimeOffset now)
    {
        if (HasCacheMe())
        {
            hints.Arm();
            hintBaseline = 0;
            StopMoving(vnav);
            elixirAttempts = 0;
            lastElixirAt = null;
            SetPhase(PotChestFarmPhase.ElixirAtCenter);
            return;
        }

        var elapsed = now - phaseStartedAt;
        if (PotPadRoute.WaitForReward(elapsed, graceForFate)) return;
        if (!graceForFate && ZoneData.IsOccultCrescentTerritory(TerritoryId))
        {
            graceForFate = PotParticipation.AllowRewardGrace(
                module.Config.ShouldFarmPotChests && module.RunMode != AutomatorRunMode.Completionist,
                FateId, TerritoryId) || Svc.Fates.Any(fate => fate.FateId == FateId);
            if (graceForFate && PotPadRoute.WaitForReward(elapsed, true))
            {
                Svc.Log.Debug($"[Pots] FATE {FateId} reward not yet observed after 25s. Waiting up to 15s more.");
                return;
            }
        }
        if (ZoneData.IsOccultCrescentTerritory(TerritoryId))
            Svc.Log.Info($"[Pots] Reward status {CacheMeStatusId} absent after {elapsed.TotalSeconds:F1}s, fate={FateId}, grace={graceForFate}.");
        MissedReward = true;
        Finish(vnav, "no Cache Me If You Can after the pot");
    }

    private void HandleElixirAtCenter(NavigationClient vnav, DateTimeOffset now)
    {
        if (hints.TryGetEventSince(hintBaseline, out var evt))
        {
            hintBaseline = evt.Revision;
            switch (evt.Kind)
            {
                case PotLogEventKind.BonusOffer:
                    SwitchToRerollPool(vnav);
                    return;
                case PotLogEventKind.CofferReveal:
                    SetPhase(PotChestFarmPhase.OpeningReveal);
                    return;
                case PotLogEventKind.Hint:
                    pool = ActivePool();
                    if (pool.Count == 0)
                    {
                        FallBackToBlind(vnav, "no pads for this pot");
                        return;
                    }

                    TryNarrowByHint(vnav, evt);
                    return;
            }
        }

        if (elixirAttempts >= MaxElixirAttempts)
        {
            if (lastElixirAt is { } used && now - used >= ElixirInterval)
            {
                FallBackToBlind(vnav, "no compass hint after the elixir");
            }

            return;
        }

        if (lastElixirAt is { } last && now - last < ElixirInterval)
        {
            return;
        }

        if (!HasElixir())
        {
            FallBackToBlind(vnav, "no Magical Elixir");
            return;
        }

        UseElixir(now);
    }

    private void HandleSearchingCandidates(NavigationClient vnav, DateTimeOffset now)
    {
        var player = Svc.Objects.LocalPlayer!;
        if (FindUnopenedRevealNear(player.Position, RevealSearchRadius, allowUntargetableWithin: UntargetableRevealRadius) is { } nearby)
        {
            BeginOpening(nearby);
            return;
        }

        var divert = reveals
            .Where(reveal => reveal.IsTargetable && !IsOpened(reveal))
            .Where(reveal => PotTreasureFilter.Distance2D(reveal.Position, player.Position) <= LiveRevealDivertRadius)
            .OrderBy(reveal => PotTreasureFilter.Distance2D(reveal.Position, player.Position))
            .FirstOrDefault();
        if (divert != null)
        {
            BeginOpening(divert);
            return;
        }

        if (hints.TryGetEventSince(hintBaseline, out var evt))
        {
            hintBaseline = evt.Revision;
            switch (evt.Kind)
            {
                case PotLogEventKind.BonusOffer:
                    SwitchToRerollPool(vnav);
                    return;
                case PotLogEventKind.CofferReveal:
                    SetPhase(PotChestFarmPhase.OpeningReveal);
                    return;
                case PotLogEventKind.Hint:
                    if (!TryNarrowByHint(vnav, evt))
                    {
                        return;
                    }

                    break;
            }
        }

        while (candidates.Count > 0 && IsPadOpened(candidates.Peek()))
        {
            candidates.Dequeue();
            elixirAttempts = 0;
        }

        if (candidates.Count == 0)
        {
            ResumeSearchOrBlind(vnav);
            return;
        }

        var target = candidates.Peek();
        var liveNearTarget = FindUnopenedRevealNear(target, ChestSearchRadius, allowUntargetableWithin: ChestSearchRadius)
                             ?? FindChestNear(target);
        if (liveNearTarget != null || (directionCheck.Pending && PotPadRoute.Arrived(player.Position, target)))
            directionCheck.End();
        else if (CheckDirection(now, player.Position)) return;
        var pathTarget = liveNearTarget?.Position ?? target;
        var staticPad = PotPadRoute.RequiresProjection(smart, liveNearTarget != null, target);
        if (staticPad)
        {
            var result = PreparePad(vnav, target, out pathTarget);
            if (result == PadResult.Wait) return;
            if (result == PadResult.Skip)
            {
                if (RememberPads) module.PotFailures.Fail(FateId, target, now);
                SkipCandidate(vnav, "no usable mesh near the pad");
                return;
            }
        }
        var distance = PotTreasureFilter.Distance2D(player.Position, pathTarget);
        if (staticPad ? !PotPadRoute.Arrived(player.Position, pathTarget) : distance > PotApproach.Reach)
        {
            settledAt = null;
            if (ExhaustedPaths(vnav, pathTarget, distance, now, staticPad,
                    bonusPad: onRerollPool && liveNearTarget == null,
                    corridor: NorthProbe && liveNearTarget == null && target == PotPadMemory.Corridor,
                    primaryPad: RememberPads && liveNearTarget == null, candidate: liveNearTarget == null))
            {
                if (RememberPads && liveNearTarget == null)
                {
                    module.PotFailures.Fail(FateId, target, now);
                    if (primaryPads.Contains(target))
                    {
                        compass.RememberBlocked(target, player.Position);
                        mtrPads?.Remember(target, player.Position);
                    }
                }
                SkipCandidate(vnav, "could not reach the pad");
                return;
            }

            if (!directionCheck.Pending && candidates.Peek() == target)
                MoveTo(vnav, pathTarget, now, staticPad: staticPad);
            return;
        }

        if (settledAt == null)
        {
            if (RememberPads) module.PotFailures.Reached(FateId, target);
            StopMoving(vnav);
            settledAt = now;
            return;
        }

        if (now - settledAt.Value < SettleDelay)
        {
            return;
        }

        if (liveNearTarget != null)
        {
            BeginOpening(liveNearTarget);
            return;
        }

        // Standing on the pad: the elixir either reveals the coffer here or
        // gives a closer hint.
        if (elixirAttempts < MaxElixirAttempts && (lastElixirAt == null || now - lastElixirAt.Value >= ElixirInterval))
        {
            if (HasElixir())
            {
                UseElixir(now);
            }
            else
            {
                elixirAttempts = MaxElixirAttempts;
            }

            return;
        }

        var lastAction = lastElixirAt is { } used && used > settledAt.Value ? used : settledAt.Value;
        if (now - lastAction >= ElixirInterval)
        {
            SkipCandidate(vnav, "no coffer at the pad");
        }
    }

    private void HandleOpeningReveal(NavigationClient vnav, DateTimeOffset now)
    {
        var player = Svc.Objects.LocalPlayer!;
        var reveal = FindActiveReveal(player.Position, now)
                     ?? (candidates.Count > 0
                         ? FindUnopenedRevealNear(candidates.Peek(), ChestSearchRadius, allowUntargetableWithin: ChestSearchRadius)
                         : null);
        if (reveal != null)
        {
            if (openTargetId != reveal.GameObjectId)
            {
                BeginOpening(reveal);
            }

            switch (TryOpen(vnav, reveal, now))
            {
                case OpenResult.Opened:
                    FinishReveal(vnav, opened: true);
                    break;
                case OpenResult.Failed:
                    FinishReveal(vnav, opened: false);
                    break;
            }

            return;
        }

        if (hints.TryGetEventSince(hintBaseline, out var evt))
        {
            hintBaseline = evt.Revision;
            if (evt.Kind == PotLogEventKind.Hint)
            {
                if (Recover && recovery.Waiting(now)) return;
                TryNarrowByHint(vnav, evt);
                return;
            }

            if (evt.Kind == PotLogEventKind.BonusOffer)
            {
                SwitchToRerollPool(vnav);
                return;
            }
        }

        if (now - phaseStartedAt >= RevealPhaseTimeout && !(Recover && recovery.Waiting(now)))
        {
            ResumeSearchOrBlind(vnav);
        }
    }

    private void HandleBlindSweep(NavigationClient vnav, DateTimeOffset now)
    {
        while (blindChests.Count > 0 && IsPadOpened(blindChests.Peek()))
        {
            blindChests.Dequeue();
            waitingForSpawnSince = null;
        }

        if (blindChests.Count == 0)
        {
            Finish(vnav, "no pads left to check");
            return;
        }

        var player = Svc.Objects.LocalPlayer!;
        var pad = blindChests.Peek();
        var waiting = Recover && recovery.Waiting(now);
        var live = waiting ? FindActiveReveal(player.Position, now)
            : GetOpenTarget() ?? FindUnopenedRevealNear(pad, ChestSearchRadius, allowUntargetableWithin: ChestSearchRadius)
                ?? FindChestNear(pad);
        if (waiting && live == null) return;
        if (live != null)
        {
            waitingForSpawnSince = null;
            if (openTargetId != live.GameObjectId)
            {
                BeginOpening(live);
            }

            switch (TryOpen(vnav, live, now))
            {
                case OpenResult.Opened:
                    MarkOpened(live);
                    hasOpenedChest = true;
                    blindChests.Dequeue();
                    ClearOpenTarget();
                    break;
                case OpenResult.Failed:
                    blindChests.Dequeue();
                    ClearOpenTarget();
                    break;
            }

            return;
        }

        var destination = pad;
        var staticPad = PotPadRoute.RequiresProjection(smart, false, pad);
        var result = staticPad ? PreparePad(vnav, pad, out destination) : PadResult.Ready;
        if (result == PadResult.Wait) return;
        var distance = PotTreasureFilter.Distance2D(player.Position, destination);
        if (result == PadResult.Skip || (staticPad ? !PotPadRoute.Arrived(player.Position, destination) : distance > PotApproach.Reach))
        {
            if (result == PadResult.Skip || ExhaustedPaths(vnav, destination, distance, now, staticPad,
                    bonusPad: onRerollPool, primaryPad: RememberPads, candidate: true))
            {
                if (result == PadResult.Skip) StopMoving(vnav);
                if (RememberPads) module.PotFailures.Fail(FateId, pad, now);
                Svc.Log.Info($"[Pots] Skipping blind pad {pad}: could not reach it.");
                blindChests.Dequeue();
                route.Reset();
                return;
            }

            if (blindChests.Peek() == pad) MoveTo(vnav, destination, now, staticPad: staticPad);
            return;
        }

        if (waitingForSpawnSince == null && RememberPads) module.PotFailures.Reached(FateId, pad);
        StopMoving(vnav);
        waitingForSpawnSince ??= now;
        if (now - waitingForSpawnSince.Value >= ChestSpawnWait)
        {
            blindChests.Dequeue();
            waitingForSpawnSince = null;
        }
    }

    // ---- Hint narrowing and pools --------------------------------------------

    private PotCompass compass = new();
    private readonly BonusCompassCheck directionCheck = new();
    private readonly PotBearingDetour primaryDetour = new();
    private PotBonusCorridor? bonusCorridor;

    private void ResetForDiversion()
    {
        steering.Reset();
        padRoute.Reset();
        waitingForSpawnSince = settledAt = lastElixirAt = null;
        elixirHintOrigin = null;
        elixirAttempts = 0;
    }

    private bool CheckDirection(DateTimeOffset now, Vector3 position)
    {
        if (!directionCheck.Pending) return false;
        if (!module.Config.PotRecoveryBoost || (!onRerollPool && !NorthProbe) ||
            hintsApplied >= MaxHintReadings || SearchRemaining(now) <= TimeSpan.FromSeconds(12))
        {
            directionCheck.End();
            return false;
        }

        var action = directionCheck.Step(now);
        if (action == BonusCompassCheck.Action.Resume)
        {
            if (directionCheck.Submitted) elixirHintOrigin = null;
            Svc.Log.Debug("[Pots] Compass unavailable; continuing existing candidates.");
            return false;
        }
        if (action == BonusCompassCheck.Action.Wait) return true;
        if (Player.IsCasting || Player.IsMoving || Automator.IsChainActive ||
            Svc.Condition[ConditionFlag.InCombat] || !HasElixir()) return true;
        if (UseElixir(now, bonusProbe: true))
        {
            directionCheck.Sent(position);
            Svc.Log.Debug("[Pots] Confirming direction before more travel.");
        }
        return true;
    }

    private bool TryNarrowByHint(NavigationClient vnav, PotLogEvent evt)
    {
        var from = elixirHintOrigin ?? evt.Origin ?? Svc.Objects.LocalPlayer?.Position ?? Vector3.Zero;
        var extraReading = directionCheck.Pending;
        if (onRerollPool || extraReading) directionCheck.Received(from);
        lastCompassOrigin = from;
        if (pool.Count == 0)
        {
            pool = ActivePool();
        }

        var available = pool.Where(p => !search.Skipped(p) && !IsPadOpened(p)).ToList();
        var survivors = compass.Select(available, candidates, from, evt.Direction, evt.Distance,
            elixirHintOrigin.HasValue, SearchRemaining(DateTimeOffset.UtcNow),
            point => ProjectProbe(vnav, point), recoverConflicts: RememberPads,
            southPrimary: SouthPrimary && !extraReading && !openTargetId.HasValue && !evidence.Pending);
        if (mtrPads != null && RememberPads && compass.Recovered && survivors.Count == 1 &&
            search.Skipped(survivors[0]) && mtrPads.SameApproach(survivors[0], from) &&
            FindUnopenedRevealNear(survivors[0], ChestSearchRadius, ChestSearchRadius) == null &&
            FindChestNear(survivors[0]) == null)
        {
            Svc.Log.Debug("[Pots] MTR compass retry would repeat a blocked approach. Checking remaining pads.");
            survivors = compass.Select(available, Array.Empty<Vector3>(), from, evt.Direction, evt.Distance,
                false, SearchRemaining(DateTimeOffset.UtcNow), point => ProjectProbe(vnav, point));
        }
        if (extraReading && survivors.Count == 0 && candidates.Count > 0)
        {
            elixirHintOrigin = null;
            Svc.Log.Debug("[Pots] Extra reading had no matches; keeping existing candidates.");
            return true;
        }
        if (compass.LocalProbe)
            Svc.Log.Info("[Pots] Short-range hint without a nearby pad; checking the local mesh.");
        else if (compass.Recovered)
            Svc.Log.Debug("[Pots] Re-evaluated unsearched pads using compass history.");

        if (module.Config.PotRecoveryBoost && elixirHintOrigin.HasValue && !compass.LocalProbe &&
            search.Loop(from, survivors.Count) && candidates.TryPeek(out var repeated) &&
            PotTreasureFilter.Distance2D(from, repeated) <= PotApproach.Reach + 1f)
        {
            SkipCandidate(vnav, "alternating probes without progress");
            ResumeSearchOrBlind(vnav);
            return false;
        }

        if (search.Observe(from, evt.Direction, evt.Distance, survivors.Count)
            && candidates.TryPeek(out var pad) && PotTreasureFilter.Distance2D(from, pad) <= PotApproach.Reach + 1f)
        {
            SkipCandidate(vnav, "three identical readings without progress");
            ResumeSearchOrBlind(vnav);
            return false;
        }

        if (hintsApplied >= MaxHintReadings)
        {
            FallBackToBlind(vnav, "compass reading limit");
            return false;
        }

        if (survivors.Count == 0)
        {
            elixirHintOrigin = null;
            candidates.Clear();
            FallBackToBlind(vnav, "no unsearched pad matches the hint");
            return false;
        }

        if (RememberPads && !openTargetId.HasValue && !extraReading && !compass.LocalProbe && survivors.Count > 1 &&
            module.PotFailures.Recent(FateId, survivors[0], DateTimeOffset.UtcNow) &&
            FindUnopenedRevealNear(survivors[0], ChestSearchRadius, ChestSearchRadius) == null &&
            FindChestNear(survivors[0]) == null &&
            module.PotFailures.PreferAlternative(FateId, survivors, from, evt.Distance, DateTimeOffset.UtcNow))
            Svc.Log.Debug($"[Pots] Recent route failure; prioritizing {survivors[0]} and retaining fallback.");
        var confirmLocal = SouthPrimary && !extraReading && elixirHintOrigin.HasValue && compass.HasCloseProbe && survivors.Count == 1;
        NarrowTo(survivors);
        if (confirmLocal) southReveal = new PotSouth1977(survivors[0]);
        if (module.Config.PotStatistics)
            Svc.Log.Info($"[Pots] Hint {evt.Direction} {evt.Distance}: {survivors.Count} pads remain. origin={from}, next={survivors[0]}, bonus={onRerollPool}.");
        else
            Svc.Log.Info($"[Pots] Hint {evt.Direction} {evt.Distance}: {survivors.Count} pads remain.");
        return true;
    }

    private void NarrowTo(IEnumerable<Vector3> survivors, bool countReading = true)
    {
        southReveal = null;
        candidates = new Queue<Vector3>(survivors);
        if (countReading) hintsApplied++;
        elixirAttempts = 0;
        lastElixirAt = null;
        elixirHintOrigin = null;
        settledAt = null;
        route.Reset();
        SetPhase(PotChestFarmPhase.SearchingCandidates);
    }

    private void ResumeSearchOrBlind(NavigationClient vnav)
    {
        ClearOpenTarget();
        if (candidates.Count > 0)
        {
            SetPhase(PotChestFarmPhase.SearchingCandidates);
            return;
        }

        if (hasOpenedChest && !EnsureSecondChancePool(vnav))
        {
            return;
        }

        if (pool.Count > 0 && hintsApplied < MaxHintReadings && HasCacheMe())
        {
            var remaining = SortByDistance(pool.Where(p => !compass.Visited(p) && !search.Skipped(p) && !IsPadOpened(p)));
            if (remaining.Count > 0)
            {
                if (RememberPads) remaining = compass.PrioritizeFallback(remaining);
                NarrowTo(remaining, countReading: !RememberPads);
                return;
            }
        }

        FallBackToBlind(vnav, "no candidates left");
    }

    private void SwitchToRerollPool(NavigationClient vnav)
    {
        if (!includeRerolls || onRerollPool)
        {
            return;
        }

        if (!TryActivateRerollPool(vnav, markOpened: true))
        {
            Finish(vnav, "no second-chance pads");
            return;
        }

        NarrowTo(pool);
    }

    private bool EnsureSecondChancePool(NavigationClient vnav)
    {
        if (onRerollPool && pool.Count > 0)
        {
            return true;
        }

        if (!includeRerolls)
        {
            Finish(vnav, "coffer opened; second-chance coffers are off");
            return false;
        }

        if (!TryActivateRerollPool(vnav, markOpened: false))
        {
            Finish(vnav, "coffer opened; no second-chance pads");
            return false;
        }

        return true;
    }

    private bool TryActivateRerollPool(NavigationClient vnav, bool markOpened)
    {
        if (rerollPads.Count == 0)
        {
            return false;
        }

        search = new PotSearchProgress();
        compass = new PotCompass();
        southReveal = null;
        elixirHintOrigin = null;
        hintsApplied = 0;
        onRerollPool = true;
        BeginBonusSearch();
        if (module.Config.PotRecoveryBoost && TerritoryId == BOCCHI.Data.ZoneData.SOUTHHORN)
        {
            StopMoving(vnav);
            directionCheck.Begin(DateTimeOffset.UtcNow, Svc.Objects.LocalPlayer?.Position);
        }
        hasOpenedChest |= markOpened;
        pool = rerollPads.ToList();
        candidates.Clear();
        route.Reset();
        Svc.Log.Info($"[Pots] Switched to {pool.Count} second-chance pads.");
        return true;
    }

    private void FallBackToBlind(NavigationClient vnav, string reason)
    {
        hints.Disarm();
        List<Vector3> positions;
        if (hasOpenedChest || onRerollPool)
        {
            if (!includeRerolls || rerollPads.Count == 0)
            {
                Finish(vnav, $"{reason}; no second-chance search");
                return;
            }

            onRerollPool = true;
            BeginBonusSearch();
            positions = rerollPads.ToList();
        }
        else
        {
            positions = ActiveBlindPads();
        }

        positions = SortByDistance(positions.Where(p => !compass.Visited(p) && !search.Skipped(p)));
        if (RememberPads) positions = compass.PrioritizeFallback(positions);
        if (positions.Count == 0)
        {
            Finish(vnav, $"{reason}; no pads");
            return;
        }

        Svc.Log.Info($"[Pots] Falling back to checking {positions.Count} pads in order: {reason}.");
        blindChests = new Queue<Vector3>(positions);
        candidates.Clear();
        waitingForSpawnSince = null;
        route.Reset();
        SetPhase(PotChestFarmPhase.BlindSweep);
    }

    private List<Vector3> ActivePool()
    {
        return hasOpenedChest || onRerollPool ? rerollPads.ToList() : primaryPads.ToList();
    }

    private List<Vector3> ActiveBlindPads()
    {
        return includeRerolls ? primaryPads.Concat(rerollPads).ToList() : primaryPads.ToList();
    }

    private static List<Vector3> SortByDistance(IEnumerable<Vector3> positions)
    {
        var from = Svc.Objects.LocalPlayer?.Position ?? Vector3.Zero;
        return positions.OrderBy(position => PotTreasureFilter.Distance2D(position, from)).ToList();
    }

    private void SkipCandidate(NavigationClient vnav, string reason)
    {
        southReveal = null;
        if (candidates.Count > 0)
        {
            Svc.Log.Info($"[Pots] Skipping pad {candidates.Peek()}: {reason}.");
            search.Skip(candidates.Dequeue());
            elixirHintOrigin = null;
        }

        elixirAttempts = 0;
        lastElixirAt = null;
        settledAt = null;
        StopMoving(vnav);
        route.Reset();
    }

    // ---- After the buff ends ---------------------------------------------------

    internal static bool AwaitingSpawn(PotReveal? own, uint zone, DateTimeOffset start,
        DateTimeOffset lost, DateTimeOffset now) =>
        now - lost < RevealSpawnGrace ||
        (own != null && own.Territory == zone && own.At >= start && own.At <= now &&
         now - own.At < RevealPhaseTimeout && now - lost < PostBuffGrace);

    private bool TryFinishRevealAfterBuff(NavigationClient vnav, DateTimeOffset now)
    {
        buffLostAt ??= now;
        if (now - buffLostAt.Value >= PostBuffGrace)
        {
            if (Recover && recovery.Unresolved && !openTargetId.HasValue)
                LogRevealTimeout(now);
            return false;
        }

        if (hints.TryGetEventSince(hintBaseline, out var evt))
        {
            hintBaseline = evt.Revision;
            if (evt.Kind == PotLogEventKind.CofferReveal)
            {
                holdingAfterBuffLoss = true;
            }
        }

        var player = Svc.Objects.LocalPlayer!;
        var reveal = FindActiveReveal(player.Position, now);
        if (reveal == null)
        {
            if (Recover && recovery.Waiting(now)) return true;
            if (!holdingAfterBuffLoss || !hasOpenedChest)
            {
                if (AwaitingSpawn(hints.OwnReveal, TerritoryId, startedAt, buffLostAt.Value, now))
                    return true;
                LogRevealTimeout(now);
                return false;
            }

            // Opening the coffer consumes the buff. A second chance gives it
            // back shortly afterwards.
            if (!rerollWaitStarted)
            {
                rerollWaitStarted = true;
                buffLostAt = now;
            }

            return includeRerolls && now - buffLostAt.Value < RerollWait;
        }

        holdingAfterBuffLoss = true;
        if (openTargetId != reveal.GameObjectId)
        {
            BeginOpening(reveal);
        }

        Phase = PotChestFarmPhase.OpeningReveal;
        var result = TryOpen(vnav, reveal, now);
        if (result == OpenResult.Opened)
        {
            MarkOpened(reveal);
            hasOpenedChest = true;
        }
        if (result != OpenResult.Pending)
            ClearOpenTarget();

        return true;
    }

    private void BeginBonusSearch()
    {
        var now = DateTimeOffset.UtcNow;
        recovery.BeginBonus(now);
        evidence.BeginBonus(now);
    }

    private void LogRevealTimeout(DateTimeOffset now)
    {
        if (revealLogged || !evidence.Pending || hints.OwnReveal is not { } own ||
            own.At < startedAt || own.Territory != TerritoryId) return;
        revealLogged = true;
        Svc.Log.Info($"[Pots] Reveal timeout: fate={FateId}, origin={own.Origin}, valid={reveals.Count}, failed={failedChests.Count}, elapsed={(now - own.At).TotalSeconds:F1}s, bonus={evidence.Bonus}, passes={evidence.Passes}, seen={evidence.Seen}, nearest={evidence.Nearest}.");
    }

    private void FinishReveal(NavigationClient vnav, bool opened)
    {
        if (opened)
        {
            MarkOpenedTarget();
            hasOpenedChest = true;
        }

        if (candidates.Count > 0)
        {
            candidates.Dequeue();
        }

        elixirAttempts = 0;
        lastElixirAt = null;
        settledAt = null;
        ClearOpenTarget();
        StopMoving(vnav);
        ResumeSearchOrBlind(vnav);
    }

    // ---- Objects -------------------------------------------------------------

    private void RefreshObjects(DateTimeOffset now)
    {
        reveals.Clear();
        chests.Clear();
        var own = hints.OwnReveal;
        var collect = evidence.BeginPass(now);
        var probe = southReveal;
        bool snapshot = probe != null && SouthPrimary && Phase == PotChestFarmPhase.SearchingCandidates;
        bool inspect = probe != null && SouthPrimary && !openTargetId.HasValue &&
            Phase == PotChestFarmPhase.OpeningReveal && recovery.Waiting(now) && probe.CanInspect(own, now);
        IGameObject? offPad = null;
        foreach (var obj in Svc.Objects)
        {
            if (obj == null || !obj.IsValid() || obj.IsDead)
            {
                continue;
            }

            if (RevealCofferBaseIds.Contains(obj.BaseId))
            {
                if (snapshot) probe?.Before(obj.GameObjectId);
                // A locked coffer must remain visible during the cast, including
                // when targetability changes or the acquisition window closes.
                if (probe != null && probe.Holds(obj.GameObjectId, openTargetId))
                {
                    reveals.Add(obj);
                    continue;
                }
                if (own == null) continue;
                var position = obj.Position;
                if (!own.Matches(position, TerritoryId, now))
                {
                    if (collect) evidence.Candidate(own.Origin, position, PotObjectEvidence.OutOfRange);
                    continue;
                }
                if (failedChests.Contains(obj.GameObjectId))
                {
                    if (collect) evidence.Candidate(own.Origin, position, PotObjectEvidence.FailedEarlier);
                    continue;
                }

                var match = PotTreasureFilter.ClassifyPad(position, potPads, otherCofferSpots);
                if (inspect && match == PotPadMatch.OffPad && probe != null && !probe.Reported &&
                    PotTreasureFilter.Distance2D(own.Origin, position) <= 10 && module.Config.PotStatistics)
                {
                    probe.Reported = true;
                    Svc.Log.Info($"[Pots] 1977 nearby off-pad coffer at {position}, targetable={obj.IsTargetable}, bearings={compass.ConfirmsProbe(position)}.");
                }
                if (match == PotPadMatch.Valid) reveals.Add(obj);
                else if (inspect && probe != null && PotTreasureFilter.Distance2D(own.Origin, position) <= 10 &&
                    probe.Observe(obj.GameObjectId, now) && match == PotPadMatch.OffPad &&
                    obj.IsTargetable && !IsOpened(obj))
                    offPad = obj;
                if (collect)
                    evidence.Candidate(own.Origin, position, match switch
                    {
                        PotPadMatch.OffPad => PotObjectEvidence.OffPad,
                        PotPadMatch.OrdinaryCloser => PotObjectEvidence.OrdinaryCloser,
                        _ when openedObjects.Contains(obj.GameObjectId) => PotObjectEvidence.AlreadyOpened,
                        _ => obj.IsTargetable ? PotObjectEvidence.Targetable : PotObjectEvidence.Untargetable
                    });
            }
            else if (obj.ObjectKind == ObjectKind.Treasure)
            {
                if (collect && own?.Matches(obj.Position, TerritoryId, now) == true)
                    evidence.Mark(PotObjectEvidence.GenericNearby);
                if (!failedChests.Contains(obj.GameObjectId) &&
                    PotTreasureFilter.IsOnPotPad(obj.Position, potPads, otherCofferSpots))
                    chests.Add(obj);
            }
        }
        if (inspect && offPad == null) probe?.Missing();
        if (offPad != null && reveals.Count == 0 && probe != null && own != null &&
            Svc.Objects.LocalPlayer is { } player &&
            probe.TryLock(own, now, compass, offPad.GameObjectId, offPad.Position, offPad.OwnerId,
                player.EntityId, potPads, otherCofferSpots))
        {
            reveals.Add(offPad);
            Svc.Log.Info($"[Pots] 1977 confirmed a new off-pad candidate at {offPad.Position} after two local hints.");
        }
    }

    private IGameObject? FindActiveReveal(Vector3 player, DateTimeOffset now)
    {
        if (GetOpenTarget() is { } current) return current;
        if (reveals.Count == 0) return null;
        // Allow for drift during a delayed spawn. Only search objects already
        // validated by RefreshObjects, never generic treasure or other players' pads.
        var origin = Recover && recovery.Waiting(now) && hints.OwnReveal is { } own ? own.Origin : player;
        return FindUnopenedRevealNear(origin, RevealSearchRadius, UntargetableRevealRadius);
    }

    private IGameObject? FindUnopenedRevealNear(Vector3 origin, float radius, float allowUntargetableWithin)
    {
        return reveals
            .Where(reveal => !IsOpened(reveal))
            .Select(reveal => (reveal, distance: PotTreasureFilter.Distance2D(reveal.Position, origin)))
            .Where(pair => pair.distance <= radius
                           && (pair.reveal.IsTargetable || (Svc.Objects.LocalPlayer is { } player
                    && PotTreasureFilter.Distance2D(player.Position, pair.reveal.Position) <= MathF.Min(UntargetableRevealRadius, allowUntargetableWithin))))
            .OrderByDescending(pair => pair.reveal.IsTargetable)
            .ThenBy(pair => pair.distance)
            .Select(pair => pair.reveal)
            .FirstOrDefault();
    }

    private IGameObject? FindChestNear(Vector3 position)
    {
        return chests
            .Where(chest => chest.IsTargetable && !IsOpened(chest))
            .Select(chest => (chest, distance: PotTreasureFilter.Distance2D(chest.Position, position)))
            .Where(pair => pair.distance <= ChestSearchRadius)
            .OrderBy(pair => pair.distance)
            .Select(pair => pair.chest)
            .FirstOrDefault();
    }

    private IGameObject? GetOpenTarget()
    {
        if (openTargetId is not { } id)
        {
            return null;
        }

        return reveals.Concat(chests).FirstOrDefault(obj => obj.GameObjectId == id);
    }

    private bool IsPadOpened(Vector3 pad)
    {
        return openedPositions.Any(position => PotTreasureFilter.Distance2D(position, pad) <= ChestSearchRadius);
    }

    private bool IsOpened(IGameObject obj)
    {
        return openedObjects.Contains(obj.GameObjectId) || IsLooted(obj);
    }

    private static unsafe bool IsLooted(IGameObject obj)
    {
        if (obj.ObjectKind == ObjectKind.Treasure)
        {
            var treasure = (FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure*)obj.Address;
            if (treasure != null
                && (treasure->Flags.HasFlag(FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure.TreasureFlags.Opened)
                    || treasure->Flags.HasFlag(FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure.TreasureFlags.FadedOut)))
            {
                return true;
            }
        }

        // Revealed pot coffers are event objects; only the loot window says
        // they were opened.
        var loot = Loot.Instance();
        if (loot == null)
        {
            return false;
        }

        foreach (var item in loot->Items)
        {
            if (item.ChestObjectId == obj.GameObjectId)
            {
                return true;
            }
        }

        return false;
    }

    private void MarkOpened(IGameObject obj)
    {
        RecordOpened(obj.GameObjectId);
        openedObjects.Add(obj.GameObjectId);
        openedPositions.Add(obj.Position);
    }

    private void MarkOpenedTarget()
    {
        if (GetOpenTarget() is { } target)
        {
            MarkOpened(target);
        }
        else if (openTargetId is { } id)
        {
            RecordOpened(id);
            openedObjects.Add(id);
            openedPositions.Add(openPosition);
        }
    }

    // ---- Opening ---------------------------------------------------------------

    private enum OpenResult
    {
        Pending,
        Opened,
        Failed,
    }

    private void BeginOpening(IGameObject target)
    {
        directionCheck.End();
        missingSince = null;
        openPosition = target.Position;
        openingInReach = false;
        openTargetId = target.GameObjectId;
        openStartedAt = DateTimeOffset.UtcNow;
        interactAttempted = false;
        route.Reset();
        if (Phase is not PotChestFarmPhase.BlindSweep)
        {
            SetPhase(PotChestFarmPhase.OpeningReveal);
        }
    }

    private void ClearOpenTarget()
    {
        missingSince = null;
        openTargetId = null;
        interactAttempted = false;
    }

    private OpenResult TryOpen(NavigationClient vnav, IGameObject target, DateTimeOffset now)
    {
        if (IsOpened(target))
        {
            StopMoving(vnav);
            MarkOpened(target);
            return OpenResult.Opened;
        }

        if (now - openStartedAt >= OpenTimeout)
        {
            StopMoving(vnav);
            failedChests.Add(target.GameObjectId);
            Svc.Log.Info($"[Pots] Gave up opening the coffer at {target.Position}.");
            return OpenResult.Failed;
        }

        var player = Svc.Objects.LocalPlayer!;
        var distance = PotTreasureFilter.Distance2D(player.Position, target.Position);
        if (player.IsCasting)
            return OpenResult.Pending;
        if (distance > PotApproach.FallbackReach)
            openingInReach = false;
        if (!openingInReach && PotApproach.CanOpen(distance, true) && distance > PotApproach.Reach
            && lastPathDestination is { } destination
            && PotTreasureFilter.Distance2D(destination, target.Position) <= 2f
            && now - lastPathIssuedAt >= TimeSpan.FromSeconds(2.5)
            && !Player.IsMoving && !vnav.IsRunning() && !vnav.IsPathfinding() && !vnav.IsSimpleMoveInProgress())
            openingInReach = true;
        if (!PotApproach.CanOpen(distance, openingInReach))
        {
            if (!ExhaustedPaths(vnav, target.Position, distance, now))
            {
                MoveTo(vnav, target.Position, now, mount: distance > MountDistance, coffer: target);
                return OpenResult.Pending;
            }
            if (!PotApproach.CanOpen(distance, true))
            {
                failedChests.Add(target.GameObjectId);
                return OpenResult.Failed;
            }
            openingInReach = true;
        }
        StopMoving(vnav);
        if (Player.IsMoving)
            return OpenResult.Pending;

        if (Svc.Condition[ConditionFlag.Mounted])
        {
            if (EzThrottler.Throttle("Pots.Dismount", 750))
            {
                BocchiActions.TryUnmount();
            }

            return OpenResult.Pending;
        }

        // Opening is a cast; interacting again would cancel it.
        if (!target.IsTargetable || !EzThrottler.Throttle("Pots.Interact", 1000))
        {
            return OpenResult.Pending;
        }

        ninjaHide.BeforeInteract(module.PluginConfig.TreasureConfig);
        if (!Interact(target))
            return OpenResult.Pending;
        interactAttempted = true;
        return IsOpened(target) ? OpenResult.Opened : OpenResult.Pending;
    }

    private static unsafe bool Interact(IGameObject target)
    {
        var targetSystem = TargetSystem.Instance();
        if (targetSystem == null || target.Address == nint.Zero)
        {
            return false;
        }

        targetSystem->InteractWithObject((GameObjectStruct*)target.Address, false);
        return true;
    }

    // ---- Elixir --------------------------------------------------------------

    private bool UseElixir(DateTimeOffset now, bool bonusProbe = false)
    {
        if (!TryUseElixirItem()) return false;

        if (!bonusProbe && Phase == PotChestFarmPhase.SearchingCandidates)
            southReveal?.Sent(now);
        if (!bonusProbe)
        {
            elixirAttempts++;
            lastElixirAt = now;
            settledAt = now;
        }
        hintBaseline = hints.Revision;
        elixirHintOrigin = Svc.Objects.LocalPlayer?.Position;
        if (!bonusProbe)
            Svc.Log.Info($"[Pots] Used the Magical Elixir ({elixirAttempts}/{MaxElixirAttempts}).");
        return true;
    }

    public static unsafe bool HasElixir()
    {
        return FindKeyItemSlot(out _) || GetInventoryCount() > 0;
    }

    private static unsafe int GetInventoryCount()
    {
        var inventory = InventoryManager.Instance();
        return inventory == null ? 0 : inventory->GetInventoryItemCount(MagicalElixirItemId);
    }

    private static unsafe bool FindKeyItemSlot(out int slot)
    {
        slot = -1;
        var inventory = InventoryManager.Instance();
        if (inventory == null)
        {
            return false;
        }

        var container = inventory->GetInventoryContainer(InventoryType.KeyItems);
        if (container == null)
        {
            return false;
        }

        for (var index = 0; index < container->Size; index++)
        {
            var item = container->GetInventorySlot(index);
            if (item != null && item->ItemId == MagicalElixirItemId && item->Quantity > 0)
            {
                slot = index;
                return true;
            }
        }

        return false;
    }

    private static unsafe bool TryUseElixirItem()
    {
        if (Svc.Condition[ConditionFlag.Mounted] || Player.IsCasting || !EzThrottler.Throttle("Pots.Elixir", 5500))
        {
            if (Svc.Condition[ConditionFlag.Mounted] && EzThrottler.Throttle("Pots.ElixirDismount", 750))
            {
                BocchiActions.TryUnmount();
            }

            return false;
        }

        var agent = AgentInventoryContext.Instance();
        if (agent == null)
        {
            return false;
        }

        if (FindKeyItemSlot(out var slot))
        {
            var result = agent->UseItem(MagicalElixirItemId, InventoryType.KeyItems, (uint)slot);
            if (result is 0 or 1)
            {
                return true;
            }
        }

        if (GetInventoryCount() > 0)
        {
            agent->UseItem(MagicalElixirItemId);
            return true;
        }

        return false;
    }

    // ---- Movement --------------------------------------------------------------

    private PadResult PreparePad(NavigationClient vnav, Vector3 seed, out Vector3 target)
    {
        if (padRoute.Cached(seed, out target)) return PadResult.Ready;
        if (padRoute.Waiting(seed, Environment.TickCount64)) return PadResult.Wait;
        return ProbePad(vnav, seed, out target);
    }

    private PadResult ProbePad(NavigationClient vnav, Vector3 seed, out Vector3 target)
    {
        target = seed;
        try
        {
            if (!vnav.IsReady()) return PadResult.Wait;
            var result = padRoute.Resolve(seed, Environment.TickCount64, point =>
                PotPadRoute.Project(point,
                    (pos, width, height) => vnav.FindNearestPointOnMesh(pos, width, height),
                    pos => vnav.FindPointOnFloor(pos, false, 1.75f)), out target,
                NorthProbe && seed == PotPadMemory.Ledge
                    ? index => PotPadRoute.LedgeProbe(seed, index,
                        (pos, width, height) => vnav.FindNearestPointOnMesh(pos, width, height),
                        pos => vnav.FindPointOnFloor(pos, false, 0.65f))
                    : null);
            if (result == PadResult.Ready && Math.Abs(seed.Y - target.Y) > 4)
                Svc.Log.Debug($"[Pots] Confirmed mesh height for {seed}: {target.Y:F2}.");
            return result;
        }
        catch (Exception e)
        {
            Svc.Log.Debug($"[Pots] Projection unavailable, retaining original route: {e.Message}");
            return padRoute.Resolve(seed, Environment.TickCount64, static p => p, out target);
        }
    }

    private void MoveTo(NavigationClient vnav, Vector3 destination, DateTimeOffset now, bool mount = true,
        bool staticPad = false, IGameObject? coffer = null)
    {
        var player = Svc.Objects.LocalPlayer!;
        if (smart ? steering.Waiting(Environment.TickCount64) : detours.Waiting(destination, now))
            return;
        var target = PathablePosition(destination, player.Position.Y);
        var distance = PotTreasureFilter.Distance2D(player.Position, target);
        if (staticPad ? PotPadRoute.Arrived(player.Position, target) : distance <= PotApproach.Reach)
        {
            StopMoving(vnav);
            return;
        }

        if (!ninjaHide.Prepare(module.PluginConfig.TreasureConfig, vnav))
        {
            return;
        }

        if (mount
            && distance > MountDistance
            && module.PluginConfig.TeleporterConfig.ShouldMount
            && ninjaHide.CanMount(module.PluginConfig.TreasureConfig)
            && !Svc.Condition[ConditionFlag.Mounted]
            && !Svc.Condition[ConditionFlag.InCombat]
            && !player.IsCasting)
        {
            if (Automator.IsChainActive)
            {
                return;
            }

            if (EzThrottler.Throttle("Pots.Mount", 3000))
            {
                StopMoving(vnav);
                Plugin.Chain.Submit(ChainHelper.MountChain(() => IsFinished || defending || Svc.Condition[ConditionFlag.InCombat] || !module.IsEnabled));
                return;
            }
        }

        var moving = vnav.IsRunning() || vnav.IsPathfinding() || vnav.IsSimpleMoveInProgress();
        var sameDestination = lastPathDestination is { } previous && Vector3.Distance(previous, target) <= 2f;
        if (sameDestination && (moving || now - lastPathIssuedAt < TimeSpan.FromSeconds(2.5)))
        {
            return;
        }

        if (!EzThrottler.Throttle("Pots.Path", 750))
        {
            return;
        }

        lastPathDestination = target;
        lastPathIssuedAt = now;
        // MTR may already have rejected an unreachable path by the next tick.
        // Count provider calls, never a mere request while the provider was busy.
        padSubmissionBaseline = vnav.Mapping?.Submissions ?? 0;

        // Coffers can sit just off the navmesh; walk the last stretch straight.
        if ((!smart || steering.Attempts == 0) && !passing && !detours.Retrying && !route.WalkedIn && PotApproach.CanWalkIn(distance, target.Y - player.Position.Y, !moving, sameDestination))
        {
            route.WalkedIn = vnav.FollowPath([player.Position, target], false);
            return;
        }

        // Keep the original game-object lock and all open/receipt checks. Never
        // ask MTR to pick between two same-type coffers or use bogus Y=-500.
        if (vnav.Mapping != null && coffer is { IsTargetable: true } && openTargetId == coffer.GameObjectId
            && !passing && !detours.Retrying && !sameDestination && route.Retries == 0
            && (!smart || steering.Attempts == 0) && RevealCofferBaseIds.Contains(coffer.BaseId)
            && InteractionApproach.Unique(coffer.BaseId, destination, openTargetId))
        {
            meshGoal = target;
            AggroAvoidanceNavigation.PathfindPot(vnav, target, smart ? steering : null, coffer.BaseId);
            return;
        }

        // Retry the real point once when a mesh snap stopped short.
        var snapped = staticPad ? padRoute.Endpoint(target) : route.Retries == 1 ? target : SnapToMesh(vnav, target);
        if (passing)
        {
            AggroAvoidanceNavigation.PathfindAndMoveToUnmodified(vnav, snapped, false);
            return;
        }
        if (smart && steering.Attempts > 0)
        {
            var offset = PotSteering.Approach(player.Position, target, steering.Attempts);
            if (ProjectProbe(vnav, offset) is { } alternate &&
                PotTreasureFilter.Distance2D(alternate, target) < PotApproach.Reach &&
                Math.Abs(alternate.Y - target.Y) <= 2f)
                snapped = alternate;
        }
        meshGoal = snapped;
        AggroAvoidanceNavigation.PathfindPot(vnav, snapped, smart ? steering : null);
        if (staticPad) padRoute.Sent(player.Position, Environment.TickCount64);
    }

    private static Vector3 PathablePosition(Vector3 position, float playerY)
    {
        // Revealed coffers can report a bogus altitude around -500.
        return position.Y < -250f ? position with { Y = playerY } : position;
    }

    private static Vector3? ProjectProbe(NavigationClient vnav, Vector3 point)
    {
        try
        {
            return vnav.FindNearestPointOnMesh(point, 2f, 4f);
        }
        catch (Exception exception)
        {
            Svc.Log.Debug($"[Pots] Local projection unavailable: {exception.Message}");
            return null;
        }
    }

    private static Vector3 SnapToMesh(NavigationClient vnav, Vector3 seed)
    {
        try
        {
            var onMesh = vnav.FindNearestPointOnMesh(seed, 8f, 30f);
            var floor = vnav.FindPointOnFloor(onMesh ?? seed, false, 8f) ?? onMesh;
            if (floor is { } point
                && PotTreasureFilter.Distance2D(point, seed) <= 12f
                && MathF.Abs(point.Y - seed.Y) <= 25f)
            {
                return point;
            }
        }
        catch (Exception exception)
        {
            Svc.Log.Debug($"[Pots] Navmesh snap failed: {exception.Message}");
        }

        return seed;
    }

    private void StopMoving(NavigationClient? vnav, bool blocked = false)
    {
        lastPathDestination = null;
        meshGoal = null;
        try
        {
            if (vnav != null && (blocked || vnav.IsRunning() || vnav.IsPathfinding() || vnav.IsSimpleMoveInProgress()))
            {
                AggroAvoidanceNavigation.Stop(vnav);
            }
        }
        catch (Exception exception)
        {
            Svc.Log.Debug($"[Pots] Could not stop navigation: {exception.Message}");
        }
    }

    private bool RetrySmart(bool threat)
    {
        float seconds = 0;
        if (Svc.Objects.LocalPlayer is { } player)
            foreach (var status in player.StatusList)
                if (status.StatusId == CacheMeStatusId)
                {
                    seconds = status.RemainingTime;
                    break;
                }
        var retry = steering.Retry(Environment.TickCount64, seconds, threat);
        Svc.Log.Debug($"[Pots] Avoidance retry={retry}, attempt={steering.Attempts}, threat={threat}, buff={seconds:F1}s.");
        return retry;
    }

    private bool ExhaustedPaths(NavigationClient vnav, Vector3 target, float distance, DateTimeOffset now,
        bool staticPad = false, bool bonusPad = false, bool corridor = false, bool primaryPad = false, bool candidate = false)
    {
        if (candidate && vnav.Mapping != null && Recover && !openTargetId.HasValue && !evidence.Pending &&
            !recovery.Unresolved && !directionCheck.Pending && !Automator.IsChainActive &&
            !ninjaHide.IsHolding && !Player.IsCasting && Svc.Objects.LocalPlayer is { } travelerAtPad)
        {
            mtrGeneration = vnav.Generation;
            mtrPads ??= new PotMtrPadWatch();
            var stalled = mtrPads.Observe(target, travelerAtPad.Position, Environment.TickCount64,
                lastPathDestination == PathablePosition(target, travelerAtPad.Position.Y) &&
                vnav.Mapping.Submissions > padSubmissionBaseline ? lastPathIssuedAt : null);
            if (stalled != PotMtrPadWatch.Result.Continue)
            {
                Svc.Log.Info($"[Pots] MTR pad {stalled}, skipping {target} after repeated attempts.");
                StopMoving(vnav, blocked: true);
                mtrPads.Pause();
                route.Reset();
                steering.Reset();
                return true;
            }
        }
        else mtrPads?.Pause();

        if (smart)
        {
            var tick = Environment.TickCount64;
            steering.Begin(PathablePosition(target, Svc.Objects.LocalPlayer?.Position.Y ?? target.Y), distance, tick);
            if (steering.Waiting(tick)) return false;
        }
        var activePass = passage.Active(target, now);
        if (passing && !activePass)
        {
            StopMoving(vnav, blocked: true);
            route.Reset();
            passing = false;
        }
        if (!passing && detours.Waiting(target, now))
            return false;
        if (meshGoal is { } goal && AggroAvoidanceNavigation.IsBlockedRoute(goal))
        {
            var circling = AggroAvoidanceNavigation.PotCircling(goal);
            StopMoving(vnav, blocked: true);
            route.Reset();
            if (smart)
            {
                var retry = RetrySmart(true);
                if (retry && corridor && !corridorChecked && !openTargetId.HasValue &&
                    hintsApplied < MaxHintReadings && Svc.Objects.LocalPlayer is { } traveler &&
                    PotPadMemory.Recheck(target, traveler.Position, lastCompassOrigin, steering.Attempts,
                        FarmTimeout - (now - startedAt)))
                {
                    corridorChecked = true;
                    module.PotFailures.Fail(FateId, target, now);
                    directionCheck.Begin(now, traveler.Position);
                    Svc.Log.Debug("[Pots] North approach blocked twice; asking for a fresh bearing.");
                }
                if (retry && primaryPad && !directionCheck.Pending && !openTargetId.HasValue &&
                    Svc.Objects.LocalPlayer is { } searcher)
                {
                    var pads = Phase == PotChestFarmPhase.BlindSweep ? blindChests : candidates;
                    if (primaryDetour.Redirect(pads, searcher.Position, steering.Attempts, SearchRemaining(now),
                            primary: true, circling: circling))
                    {
                        ResetForDiversion();
                        Svc.Log.Info("[Pots] Blocked primary route; checking another bearing before returning to the pad.");
                        return false;
                    }
                    // Adjacent candidates sometimes all lead down the blocked corridor.
                    // Keep the full normal retry budget for the only remaining option.
                    if (PotBearingDetour.MoveOn(pads.Count, distance, steering.Attempts, circling))
                        return true;
                }
                if (retry && bonusPad && module.Config.PotRecoveryBoost && !openTargetId.HasValue &&
                    Phase is PotChestFarmPhase.SearchingCandidates or PotChestFarmPhase.BlindSweep &&
                    Svc.Objects.LocalPlayer is { } local)
                {
                    if (TerritoryId == ZoneData.SOUTHHORN && Phase == PotChestFarmPhase.SearchingCandidates &&
                        steering.Attempts == 2 && directionCheck.Recheck(now, local.Position))
                        settledAt = null;
                    var pads = Phase == PotChestFarmPhase.BlindSweep ? blindChests : candidates;
                    if (directionCheck.Pending || recovery.Unresolved || pads.Count < 2) return false;
                    var choice = (bonusCorridor ??= new PotBonusCorridor()).Blocked(pads, local.Position,
                        steering.Attempts, Environment.TickCount64, SearchRemaining(now));
                    if (choice == PotBonusCorridor.Decision.Redirect)
                    {
                        ResetForDiversion();
                        Svc.Log.Info("[Pots] Bonus route blocked repeatedly; trying another bearing, retaining old pad.");
                    }
                    else if (choice == PotBonusCorridor.Decision.MoveOn)
                    {
                        Svc.Log.Debug("[Pots] Two fresh blocks in the same bonus corridor; moving to the next pad.");
                        return true;
                    }
                }
                return !retry;
            }
            if (circling || detours.Exhausted(target, now, distance))
            {
                if (!passage.Begin(target, now))
                    return true;
                passing = true;
                detours = new PotDetourBudget();
                Svc.Log.Info("[Pots] Repeated blocked detours; using original route for up to 15s.");
            }
            else
                Svc.Log.Info("[Pots] Blocked route stopped; retrying in 2s.");
            return false;
        }
        var paused = Automator.IsChainActive || ninjaHide.IsHolding || Player.IsCasting;
        if (staticPad && !paused && Svc.Objects.LocalPlayer is { } player &&
            padRoute.Stalled(player.Position, Environment.TickCount64) && !Player.IsMoving && vnav.IsReady() &&
            !vnav.IsRunning() && !vnav.IsPathfinding() && !vnav.IsSimpleMoveInProgress())
        {
            Svc.Log.Debug($"[Pots] No progress on two idle route submissions for {target}.");
            StopMoving(vnav, blocked: true);
            route.Reset();
            return true;
        }
        if (smart && steering.TakeProgress()) paused = true;
        var decision = route.Observe(target, distance, now, paused, Player.IsMoving);
        if (decision == PotPathDecision.Continue)
            return false;
        StopMoving(vnav, blocked: smart);
        if (smart)
        {
            route.Reset();
            return !RetrySmart(false);
        }
        if (decision == PotPathDecision.Exhausted)
            return true;
        Svc.Log.Debug($"[Pots] Replanning from current position, retry {route.Retries}.");
        return false;
    }
}
