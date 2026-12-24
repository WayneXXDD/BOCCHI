using ECommons.Automation;
using BOCCHI.Modules.Automator.Pots;
using Dalamud.Game.ClientState.Conditions;
using BOCCHI.Modules.Buff;
using BOCCHI.Modules.Carrots;
using BOCCHI.Modules.MobFarmer;
using BOCCHI.Modules.Treasure;
using BOCCHI.Modules.Teleporter;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using BOCCHI.Pathfinding;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Ocelot;
using Ocelot.Chain;
using Ocelot.IPC;
using Ocelot.Modules;
using Ocelot.Windows;
using System;
using System.Collections.Generic;
using System.Linq;
using BocchiActions = BOCCHI.ActionHelpers.Actions;

namespace BOCCHI.Modules.Automator;

[OcelotModule(int.MaxValue - 1)]
public class AutomatorModule : Module
{
    private const long DeathReturnRetryMs = 10_000;

    private bool vnavmeshFailureReported;

    private readonly AutomatorRunStateMachine runState = new();

    private readonly DirectRsrControl directRsr = new();
    private bool disableAiProviderOnStop;

    private bool startSideEffectsPrepared;

    private int stopDrainAttempts;

    private bool movementProvidersStopped;

    private readonly DeathReturnTracker deathReturnTracker = new();

    private bool deathAutomationStopped;

    private int deathStopDrainAttempts;

    private bool deathMovementProvidersStopped;

    private long? potDeathDelay;
    private bool deathReturnPending;

    private long deathReturnConfirmationDeadlineMs;

    public override AutomatorConfig Config
    {
        get => PluginConfig.AutomatorConfig;
    }

    public override bool IsEnabled
    {
        get => Config.IsPropertyEnabled(nameof(Config.Enabled));
    }

    public readonly Automator automator = new();

    public readonly InstanceRotationController instanceRotation = new();

    public readonly Panel panel = new();

    public readonly PotCycleTracker potCycles = new();
    internal readonly PotIslands Islands = new();
    internal readonly PotJournal Journal = new();
    internal readonly PotPadMemory PotFailures = new();
    internal readonly PotAttendance Attendance = new();

    private void TrackPotAttendance()
    {
        var zone = Svc.ClientState.TerritoryType;
        if (!Config.PotStatistics || !runState.CanRunWork || !Config.ShouldFarmPotChests ||
            RunMode == AutomatorRunMode.Completionist || IsIndependentNavigationRunning ||
            !BOCCHI.Data.ZoneData.IsOccultCrescentTerritory(zone) || Svc.Objects.LocalPlayer == null ||
            Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51])
        {
            Attendance.Reset();
            Journal.ClearStand();
            return;
        }

        var live = potCycles.Get(zone).CurrentActivePotFateId;
        var now = DateTimeOffset.UtcNow;
        var atStand = live == 0 && automator.Activity is PotWaitActivity wait &&
                      Svc.Objects.LocalPlayer is { } player && wait.AtStand(player.Position) ? wait.PotFateId : 0u;
        Journal.Sample(now, live, atStand);
        if (live != 0 && ((automator.Activity is { } work && work is not PotWaitActivity &&
            (work is not FateActivity || work.data.Id != live)) ||
            (automator.PotFarm is { } hunt && hunt.FateId != live)))
        {
            Attendance.Reset();
            Journal.ClearStand();
            return;
        }
        if (live != 0 && RunMode != AutomatorRunMode.PotsAndTreasure &&
            (!Config.ShouldDoFates || !PotContext.IsPotWanted(Config, live)))
        {
            Attendance.Reset();
            Journal.ClearStand();
            return;
        }
        var activity = automator.Activity as FateActivity;
        var missed = Attendance.Observe(now, live, activity?.data.Id ?? 0,
            activity?.HasParticipated == true, out var selected);
        if (automator.PotFarm is { } farm) Attendance.Joined(farm.FateId);
        if (missed == 0 || automator.PotFarm?.FateId == missed || PotChestFarm.HasCacheMe()) return;
        Journal.RecordMiss(now, selected, missed);
        Svc.Log.Info($"[Pots] Missed live FATE {missed}, selected={selected}, no participation confirmed.");
    }
    internal bool SmartPots => Config.PotRotation && Config.ShouldAutoRotateInstance &&
        Config.ShouldFarmPotChests && (RunMode == AutomatorRunMode.PotsAndTreasure ||
        (RunMode == AutomatorRunMode.Full && Config.ShouldPreferPotFates));

    private DateTimeOffset acceptIslandAfter;
    private bool journalLoaded;
    private void LoadJournal()
    {
        if (journalLoaded) return;
        Journal.Load(System.IO.Path.Combine(Svc.PluginInterface.ConfigDirectory.FullName, "pot-days.json"));
        journalLoaded = true;
    }

    internal void CountPot(DateTimeOffset now, PotChestFarm farm, bool opened, string reason)
    {
        if (!Config.PotStatistics) return;
        LoadJournal();
        Journal.Finish(now, opened, reason, farm.OpenedBonus, farm.ArrivedEarly, farm.MissedReward, farm.UnopenedReveal);
    }

    private void UpdatePotIsland()
    {
        var now = DateTimeOffset.UtcNow;
        var zone = Svc.ClientState.TerritoryType;
        var inside = BOCCHI.Data.ZoneData.IsOccultCrescentTerritory(zone);
        if (Config.PotStatistics)
        {
            LoadJournal();
            Journal.Tick(now, inside && runState.CanRunWork && Config.ShouldFarmPotChests &&
                RunMode != AutomatorRunMode.Completionist && !IsIndependentNavigationRunning);
        }
        else if (journalLoaded) Journal.Tick(now, false);
        if (!(Config.PotRotation || Config.PotStatistics) || !Config.FarmPotChests)
        {
            if (Islands.Current.Valid || Islands.Travelling)
            {
                Islands.Cancel();
                Islands.Unbind(potCycles);
            }
            return;
        }
        if (!inside || now < acceptIslandAfter || Svc.Objects.LocalPlayer == null ||
            Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51]) return;
        var server = BOCCHI.Modules.CeCrowdsource.CeZoneServerId.Current;
        if (!Islands.Bind(potCycles, new(zone, server), now, Config.PotRotation)) return;
        if (Islands.Arrived(now, Config) is bool same)
        {
            if (Config.PotStatistics) Journal.Rotation(now, same);
            Svc.Log.Info($"[Pots] Entered {zone}/{server}, same island: {same}.");
        }
    }

    public readonly PotHintTracker potHints = new();

    public AutomatorRunMode RunMode { get; private set; } = AutomatorRunMode.Full;

    /// <summary>Starts Pots &amp; Treasure, or switches a running automator to it.</summary>
    public void RequestPotsAndTreasure(bool enabled)
    {
        RequestRunMode(AutomatorRunMode.PotsAndTreasure, enabled);
    }

    /// <summary>Starts Completionist, or switches a running automator to it.</summary>
    public void RequestCompletionist(bool enabled)
    {
        RequestRunMode(AutomatorRunMode.Completionist, enabled);
    }

    private void RequestRunMode(AutomatorRunMode mode, bool enabled)
    {
        if (!enabled)
        {
            if (RunMode == mode)
            {
                RequestEnabled(false);
            }

            return;
        }

        if (RequestedEnabled && RunMode != mode)
        {
            // Switching while running: drop whatever the previous mode was doing.
            Plugin.Chain.Abort();
            try
            {
                GetIPCSubscriber<VNavmesh>().Stop();
            }
            catch (Exception exception)
            {
                Svc.Log.Warning(exception, $"Could not stop vnavmesh while switching to {mode}.");
            }

            PromeRotationController.Stop();
            SetAiProviderEnabled(false);
        }

        RunMode = mode;
        automator.Refresh();
        if (!RequestedEnabled)
        {
            RequestEnabled(true);
        }
    }

    private long nextPotCycleUpdateAt;

    public readonly Random random = new();

    public AutomatorRunState RunState => runState.State;

    public string? RunStateDetail => runState.Detail;

    public bool RequestedEnabled => runState.TargetEnabled;

    public bool IsIndependentNavigationRunning
    {
        get
        {
            // A hunt the automator itself runs is not independent navigation.
            var treasureRunning = TryGetModule<TreasureModule>(out var treasure)
                                  && treasure?.IsHuntRunning == true
                                  && !automator.ManagedHunt.IsManaging;
            var carrotsRunning = TryGetModule<CarrotsModule>(out var carrots)
                                 && carrots?.OwnsNavigation == true;
            // While the farmer yields to a magic pot it has handed navigation to us.
            var mobFarmerRunning = TryGetModule<MobFarmerModule>(out var mobFarmer)
                                   && mobFarmer?.Farmer.OwnsNavigation == true;
            return treasureRunning || carrotsRunning || mobFarmerRunning;
        }
    }

    public AutomatorModule(Plugin plugin, Config config)
        : base(plugin, config)
    {
        config.AutomatorConfig.Enabled = false;
        config.Save();

        Svc.AddonLifecycle.RegisterListener(
            AddonEvent.PostDraw,
            "ContentsFinderConfirm",
            OnContentsFinderConfirmPostDraw);
        Svc.AddonLifecycle.RegisterListener(
            AddonEvent.PostDraw,
            "SelectYesno",
            OnDeathReturnSelectYesnoPostDraw);
        potHints.Start();
    }

    public override void Dispose()
    {
        Journal.Flush();
        directRsr.Dispose();
        potHints.Dispose();
        Svc.AddonLifecycle.UnregisterListener(
            AddonEvent.PostDraw,
            "ContentsFinderConfirm",
            OnContentsFinderConfirmPostDraw);
        Svc.AddonLifecycle.UnregisterListener(
            AddonEvent.PostDraw,
            "SelectYesno",
            OnDeathReturnSelectYesnoPostDraw);
    }


    public override void PostUpdate(UpdateContext context)
    {
        // The pot timer is shown even when the automator is off.
        var tick = Environment.TickCount64;
        if (tick >= nextPotCycleUpdateAt)
        {
            nextPotCycleUpdateAt = tick + 500;
            UpdatePotIsland();
            PotContext.UpdateCycles(this);
            TrackPotAttendance();
            if (Islands.Current.Valid)
                Islands.Observe(potCycles.Get(Islands.Current.Territory), DateTimeOffset.UtcNow);
            UpdateForkedTowerEntry();
        }

        var running = UpdateAutomation(context);
        if (Config.DirectRsrControl || directRsr.Pending)
        {
            var combat = running && Config.DirectRsrControl && runState.CanRunWork
                         && !automator.ManagedHunt.IsManaging && automator.WantsRsr();
            if (!directRsr.Update(combat, tick))
                RequestEnabled(false);
        }
    }

    private bool UpdateAutomation(UpdateContext context)
    {
        if (HandleDeathReturn())
        {
            return false;
        }

        if (!Config.Enabled)
        {
            return false;
        }

        if (IsIndependentNavigationRunning)
        {
            automator.SuspendForIndependentNavigation("independent navigation");
            return false;
        }

        if (!EnsureVnavmeshAvailable())
        {
            return false;
        }

        if (RunState == AutomatorRunState.Starting && !AdvanceStartRequest())
        {
            return false;
        }

        if (!runState.CanRunWork)
        {
            return false;
        }

        instanceRotation.PollDailyRoutinesCommandModules(this);
        if (instanceRotation.PostUpdate(this))
        {
            return false;
        }

        automator.PostUpdate(this, context.Framework);
        return true;
    }


    // Tracked while off too, so starting by hand inside the tower is not undone.
    private bool wasInsideForkedTower;

    /// <summary>BossMod takes over inside the tower; the automator would only fight it.</summary>
    private void UpdateForkedTowerEntry()
    {
        var inside = ForkedTowerRegistration.IsInsideTowerNow();
        var justEntered = inside && !wasInsideForkedTower;
        wasInsideForkedTower = inside;
        if (!justEntered || !Config.Enabled || !Config.AutoRegisterForForkedTower)
        {
            return;
        }

        Svc.Log.Info("[Automator] Entered the Forked Tower; turning the automator off.");
        Svc.Chat.Print(T("messages.forked_tower_entered"));
        DisableIllegalMode();
    }

    public override bool RenderMainUi(RenderContext context)
    {
        panel.Draw(this);
        return true;
    }

    public override void OnTerritoryChanged(uint id)
    {
        Attendance.Reset();
        Journal.ClearVisit();
        Islands.TerritoryChanged(potCycles, id);
        acceptIslandAfter = DateTimeOffset.UtcNow.AddSeconds(3);
        directRsr.Update(false, Environment.TickCount64);
        ResetDeathReturn();
        var preservingReturn = GetModule<TeleporterModule>().ShouldPreserveReturn(id);

        if (preservingReturn)
        {
            // Cover manual, idle and navigation returns as well as event-end
            // returns. A merely queued return must not survive leaving the island.
            Svc.Log.Info($"Preserving active Return across territory change to {id}.");
            return;
        }

        // Navigation and submitted activity chains are territory-bound. Always
        // terminate them before refreshing, including South Horn <-> North Horn.
        Plugin.Chain.Abort();
        AggroAvoidanceNavigation.Stop();
        if (TryGetIPCSubscriber<VNavmesh>(out var navigation) && navigation != null)
        {
            TryStopStep(() => AggroAvoidanceNavigation.Stop(navigation), "stop vnavmesh after territory change");
        }
        SetAiProviderEnabled(false);
        PromeRotationController.Stop();

        automator.Refresh();
        instanceRotation.OnTerritoryChanged(id);

        if (BOCCHI.Data.ZoneData.IsOccultCrescentTerritory(id))
        {
            return;
        }

        if (InstanceRotationController.IsTransitionActive)
        {
            return;
        }

        RequestEnabled(false);
    }

    public static void ToggleIllegalMode(OcelotPlugin plugin)
    {
        var module = plugin.Modules.GetModule<AutomatorModule>();
        module.RequestEnabled(!module.RequestedEnabled);

        if (Svc.PluginInterface.InstalledPlugins.Any(p => p.InternalName == "AEAssistV3" && p.IsLoaded))
        {
            Chat.ExecuteCommand("/aeTargetSelector off");
        }
    }

    public void RequestEnabled(bool enabled)
    {
        var action = runState.RequestEnabled(enabled);
        switch (action)
        {
            case AutomatorRunAction.BeginStart:
                BeginStartRequest();
                break;
            case AutomatorRunAction.BeginStop:
                BeginStopRequest();
                break;
        }
    }

    public void EnableIllegalMode()
    {
        RequestEnabled(true);
    }

    public void DisableIllegalMode()
    {
        RequestEnabled(false);
    }

    private void SetStartStage(string detail)
    {
        if (runState.Detail == detail)
            return;
        runState.SetStartingDetail(detail);
        Svc.Log.Info($"Automation start: {detail}");
    }

    private void BeginStartRequest()
    {
        Svc.Log.Info($"Automation requested in territory {Svc.ClientState.TerritoryType}.");
        var vnavmesh = GetVnavmeshAvailability();
        var readiness = AutomatorStartPolicy.Evaluate(
            vnavmesh.IsAvailable,
            IsPluginLoaded("Lifestream"));
        if (readiness != AutomatorStartReadiness.Ready)
        {
            var reason = readiness == AutomatorStartReadiness.VnavmeshUnavailable
                ? vnavmesh.Status == VnavmeshAvailabilityStatus.Missing
                    ? T("run_state.vnavmesh_missing")
                    : T("run_state.vnavmesh_not_loaded")
                : T("run_state.lifestream_not_loaded");
            FailStartRequest(reason, cleanupRuntime: false);
            if (readiness == AutomatorStartReadiness.VnavmeshUnavailable)
            {
                ReportVnavmeshFailure(vnavmesh);
            }
            else
            {
                var message = string.Format(T("messages.start_failed"), reason);
                Svc.Log.Warning(message);
                Svc.Chat.PrintError(message);
            }
            return;
        }

        vnavmeshFailureReported = false;
        Config.Enabled = true;
        startSideEffectsPrepared = false;
        SetStartStage(BOCCHI.Data.ZoneData.IsInOccultCrescent()
            ? T("run_state.waiting_dependencies")
            : T("run_state.preparing_entry"));
    }

    private bool AdvanceStartRequest()
    {
        if (!TryGetIPCSubscriber<VNavmesh>(out var navigation)
            || navigation == null
            || !navigation.IsReady())
        {
            SetStartStage(T("run_state.waiting_vnavmesh"));
            return false;
        }

        if (!TryGetIPCSubscriber<Lifestream>(out var lifestream)
            || lifestream == null
            || !lifestream.IsReady())
        {
            SetStartStage(T("run_state.waiting_lifestream"));
            return false;
        }

        if (!startSideEffectsPrepared)
        {
            if (!Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat])
            {
                SetAiProviderEnabled(false);
            }
            PromeRotationController.Stop();
            startSideEffectsPrepared = true;
        }

        if (!BOCCHI.Data.ZoneData.IsInOccultCrescent())
        {
            SetStartStage(T("run_state.preparing_entry"));
            if (!instanceRotation.TryStartFromOutside(this))
            {
                FailStartRequest(T("run_state.entry_request_failed"));
                return false;
            }

            instanceRotation.PollDailyRoutinesCommandModules(this);
            instanceRotation.PostUpdate(this);
            if (instanceRotation.State == InstanceRotationState.Failed)
            {
                FailStartRequest(instanceRotation.FailureReason ?? T("run_state.entry_preparation_failed"));
            }
            return false;
        }

        Svc.Log.Info("Automation started inside Occult Crescent.");
        runState.CompleteStart();
        Svc.Chat.Print(T("messages.on"));
        return true;
    }

    private void FailStartRequest(string reason, bool cleanupRuntime = true)
    {
        Config.Enabled = false;
        RunMode = AutomatorRunMode.Full;
        if (cleanupRuntime)
        {
            instanceRotation.Reset();
            automator.Refresh();
            PromeRotationController.Stop();
        }
        startSideEffectsPrepared = false;
        Svc.Log.Warning($"Automation failed to start: {reason}");
        runState.FailStart(reason);
        PluginConfig.Save();
    }

    private void BeginStopRequest()
    {
        ResetDeathReturn();
        disableAiProviderOnStop = Config.ShouldToggleAiProvider;
        Config.Enabled = false;
        startSideEffectsPrepared = false;
        stopDrainAttempts = 0;
        movementProvidersStopped = false;
        Svc.Log.Info("Automation stop requested; cancelling local work immediately.");
        StopLocalAutomation();
        movementProvidersStopped = TryStopMovementProviders();
        _ = Svc.Framework.RunOnTick(CompleteStopRequest);
    }

    private void StopLocalAutomation(bool preserveNorthHornCarrotForDeath = false)
    {
        directRsr.Update(false, Environment.TickCount64);
        AggroAvoidanceNavigation.Stop();
        Islands.Cancel();
        TryStopStep(instanceRotation.Reset, "reset instance rotation");
        TryStopStep(() => automator.ManagedHunt.Stop(this), "stop the managed treasure hunt");
        TryStopStep(automator.Refresh, "refresh the automator");
        RunMode = AutomatorRunMode.Full;

        if (TryGetModule<TreasureModule>(out var treasure) && treasure != null)
        {
            TryStopStep(treasure.StopHunt, "stop treasure hunting");
        }
        if (TryGetModule<CarrotsModule>(out var carrots) && carrots != null)
        {
            if (preserveNorthHornCarrotForDeath)
                TryStopStep(carrots.StopHuntForDeath, "pause North Horn carrot hunting for death");
            else
                TryStopStep(carrots.StopHunt, "stop carrot hunting");
        }
        // The farmer stops a Pots & Treasure run it started once the pot is
        // done; that stop must leave the farmer running.
        if (TryGetModule<MobFarmerModule>(out var mobFarmer)
            && mobFarmer != null
            && !mobFarmer.Farmer.KeepRunningWhenAutomatorStops)
        {
            TryStopStep(mobFarmer.Farmer.DisableFarmerMode, "stop mob farming");
        }
        if (TryGetModule<BuffModule>(out var buffs) && buffs != null)
        {
            TryStopStep(buffs.BuffManager.CancelPending, "cancel pending buffs");
        }

        TryStopStep(PromeRotationController.Stop, "stop rotation");
        TryStopStep(Plugin.Chain.Abort, "abort the plugin chain");
        TryStopStep(ChainManager.AbortAll, "abort automation queues");
        TryStopStep(() => Svc.Targets.Target = null, "clear the current target");
    }

    private bool HandleDeathReturn()
    {
        // An independent North Horn carrot hunt owns its seconds-based recovery.
        if (TryGetModule<CarrotsModule>(out var carrots) && carrots?.OwnsDeathRecovery == true)
        {
            ResetDeathReturn();
            return false;
        }
        var nowMs = Environment.TickCount64;
        var eligible = Config.Enabled
                       && runState.CanRunWork
                       && Config.ShouldAutoReturnAfterDeath
                       && BOCCHI.Data.ZoneData.IsInOccultCrescent();
        // Refresh destroys PotFarm, so snapshot the delay only at the start of this death.
        if (eligible && Player.IsDead && !deathAutomationStopped && automator.PotFarm != null)
            potDeathDelay = PotContext.ReturnDelay(Config.PotReturnSeconds);
        var delay = potDeathDelay ?? DeathReturnPolicy.GetTimeoutMs(Config.DeathReturnMinutes);
        var decision = deathReturnTracker.Update(
            eligible,
            Player.IsDead,
            nowMs,
            delay,
            DeathReturnRetryMs);

        if (decision == DeathReturnDecision.Reset)
        {
            ResetDeathReturn();
            return false;
        }

        if (!deathAutomationStopped)
        {
            StopLocalAutomationForDeath();
            deathAutomationStopped = true;
        }
        else
        {
            DrainMovementProvidersForDeath();
        }

        if (decision == DeathReturnDecision.Trigger)
        {
            // UseAction can report false even though the game opened the
            // Return confirmation, so keep the confirmation window open for
            // every request; the dialog handler only clicks while dead.
            deathReturnPending = true;
            deathReturnConfirmationDeadlineMs = nowMs + DeathReturnRetryMs;
            try
            {
                var accepted = BocchiActions.Return.TryCast();
                BOCCHI.Chains.ReturnRequestLedger.RecordRequest(nowMs);
                Svc.Log.Info(
                    $"Player remained dead for {delay / 1000} second(s); Return accepted={accepted}.");
            }
            catch (Exception exception)
            {
                Svc.Log.Warning(exception, "Could not request Return for the dead player; the request will retry.");
            }
        }

        return true;
    }

    private void StopLocalAutomationForDeath()
    {
        Svc.Log.Info("Player is dead; suspending local automation while waiting for resurrection or timed Return.");
        StopLocalAutomation(preserveNorthHornCarrotForDeath: true);
        TryStopStep(() => SetAiProviderEnabled(false), "release the AI provider while dead");
        DrainMovementProvidersForDeath();
    }

    private void DrainMovementProvidersForDeath()
    {
        if (!AutomatorStopPolicy.ShouldRetry(deathMovementProvidersStopped, deathStopDrainAttempts))
        {
            return;
        }

        deathStopDrainAttempts++;
        deathMovementProvidersStopped = TryStopMovementProviders(deathStopDrainAttempts);
        if (!deathMovementProvidersStopped && deathStopDrainAttempts == AutomatorStopPolicy.MaxAttempts)
        {
            Svc.Log.Warning(
                "Death recovery exhausted movement-provider drain attempts; local tasks remain cancelled.");
        }
    }

    private void ResetDeathReturn()
    {
        potDeathDelay = null;
        deathReturnTracker.Reset();
        deathAutomationStopped = false;
        deathStopDrainAttempts = 0;
        deathMovementProvidersStopped = false;
        deathReturnPending = false;
        deathReturnConfirmationDeadlineMs = 0;
    }

    private void CompleteStopRequest()
    {
        if (!movementProvidersStopped)
        {
            stopDrainAttempts++;
            movementProvidersStopped = TryStopMovementProviders(stopDrainAttempts);
            if (AutomatorStopPolicy.ShouldRetry(movementProvidersStopped, stopDrainAttempts))
            {
                _ = Svc.Framework.RunOnTick(CompleteStopRequest);
                return;
            }

            if (!movementProvidersStopped)
            {
                Svc.Log.Warning(
                    $"Automation stop exhausted {AutomatorStopPolicy.MaxAttempts} IPC drain attempts; "
                    + "local work remains cancelled.");
            }
        }

        try
        {
            if (disableAiProviderOnStop)
            {
                TryStopStep(() => Config.AiProvider.Off(), "release the AI provider");
            }

            if (Svc.PluginInterface.InstalledPlugins.Any(p => p.InternalName == "AEAssistV3" && p.IsLoaded))
            {
                TryStopStep(() => Chat.ExecuteCommand("/aeTargetSelector off"), "disable AE target selection");
                TryStopStep(() => Chat.ExecuteCommand("/aepull off"), "disable AE pulling");
            }

            PluginConfig.Save();
        }
        finally
        {
            disableAiProviderOnStop = false;
            stopDrainAttempts = 0;
            movementProvidersStopped = false;
            runState.CompleteStop();
            Svc.Log.Info("Automation stop completed.");
            Svc.Chat.Print(T("messages.off"));
        }
    }

    public void RequestStopAll()
    {
        if (runState.RequestStopAll() == AutomatorRunAction.BeginStop)
        {
            BeginStopRequest();
        }
    }

    public void PrepareForIndependentNavigation(string owner)
    {
        Svc.Log.Info($"{owner} is taking navigation ownership; cancelling automatic activity and return work.");
        automator.SuspendForIndependentNavigation(owner);
        Islands.Cancel();
        TryStopStep(instanceRotation.Reset, "reset instance rotation for independent navigation");
        TryStopStep(() => { AggroAvoidanceNavigation.Stop(); }, "stop automatic pathfinding for independent navigation");
        TryStopStep(PromeRotationController.Stop, "stop automatic combat for independent navigation");
        TryStopStep(() => SetAiProviderEnabled(false), "release the AI provider for independent navigation");
        TryStopStep(Plugin.Chain.Abort, "abort the automatic chain for independent navigation");
        TryStopStep(ChainManager.AbortAll, "abort automatic queues for independent navigation");
        _ = TryStopMovementProviders();
    }

    private bool TryStopMovementProviders(int completedAttempts = 0)
    {
        var navigationStopped = !IsPluginLoaded(VnavmeshAvailabilityPolicy.PluginInternalName);
        if (!navigationStopped)
        {
            try
            {
                if (TryGetIPCSubscriber<VNavmesh>(out var navigation) && navigation != null)
                {
                    AggroAvoidanceNavigation.Stop(navigation);
                    navigationStopped = true;
                }
            }
            catch (Exception exception)
            {
                LogStopDrainFailure(exception, "vnavmesh", completedAttempts);
            }
        }

        var lifestreamStopped = !IsPluginLoaded("Lifestream");
        if (!lifestreamStopped)
        {
            try
            {
                if (TryGetIPCSubscriber<Lifestream>(out var lifestream) && lifestream != null)
                {
                    lifestream.Abort();
                    lifestreamStopped = true;
                }
            }
            catch (Exception exception)
            {
                LogStopDrainFailure(exception, "Lifestream", completedAttempts);
            }
        }

        return navigationStopped && lifestreamStopped;
    }

    private static void LogStopDrainFailure(Exception exception, string provider, int completedAttempts)
    {
        if (completedAttempts is 0 or 1 || completedAttempts == AutomatorStopPolicy.MaxAttempts)
        {
            Svc.Log.Warning(exception, $"Automation stop is waiting for {provider} IPC to become available.");
        }
    }

    private static void TryStopStep(Action action, string description)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            Svc.Log.Warning(exception, $"Could not {description} while stopping automation.");
        }
    }

    public VnavmeshAvailabilityCheck GetVnavmeshAvailability()
    {
        var plugin = Svc.PluginInterface.InstalledPlugins.FirstOrDefault(p =>
            string.Equals(p.InternalName, VnavmeshAvailabilityPolicy.PluginInternalName, StringComparison.OrdinalIgnoreCase));

        return VnavmeshAvailabilityPolicy.Evaluate(
            plugin != null,
            plugin?.IsLoaded == true,
            plugin?.Version);
    }

    private bool EnsureVnavmeshAvailable()
    {
        var check = GetVnavmeshAvailability();
        if (check.IsAvailable)
        {
            vnavmeshFailureReported = false;
            return true;
        }

        if (Config.Enabled)
        {
            RequestEnabled(false);
        }

        ReportVnavmeshFailure(check);
        return false;
    }

    private static bool IsPluginLoaded(string internalName)
    {
        return Svc.PluginInterface.InstalledPlugins.Any(plugin =>
            string.Equals(plugin.InternalName, internalName, StringComparison.OrdinalIgnoreCase)
            && plugin.IsLoaded);
    }

    private void ReportVnavmeshFailure(VnavmeshAvailabilityCheck check)
    {
        if (vnavmeshFailureReported)
        {
            return;
        }

        var reason = check.Status switch
        {
            VnavmeshAvailabilityStatus.Missing => T("run_state.vnavmesh_missing"),
            VnavmeshAvailabilityStatus.NotLoaded => T("run_state.vnavmesh_not_loaded"),
            _ => T("run_state.vnavmesh_unknown"),
        };
        var message = string.Format(T("messages.automation_disabled"), reason);
        Svc.Log.Warning(message);
        Svc.Chat.PrintError(message);
        vnavmeshFailureReported = true;
    }

    public void SetAiProviderEnabled(bool enabled)
    {
        if (!Config.ShouldToggleAiProvider)
        {
            return;
        }

        if (enabled)
        {
            Config.AiProvider.On();
        }
        else
        {
            Config.AiProvider.Off();
        }
    }

    private unsafe void OnContentsFinderConfirmPostDraw(AddonEvent type, AddonArgs args)
    {
        var addon = (AddonContentsFinderConfirm*)args.Addon.Address;
        if (addon == null
            || !addon->AtkUnitBase.IsVisible
            || addon->CommenceButton == null
            || !addon->CommenceButton->IsEnabled
            || addon->CommenceButton->AtkResNode == null
            || !addon->CommenceButton->AtkResNode->IsVisible()
            || !instanceRotation.TryReserveEntryConfirmationAttempt())
        {
            return;
        }

        addon->AtkUnitBase.FireCallbackInt(8);
        instanceRotation.RecordEntryConfirmationClick();
    }

    private unsafe void OnDeathReturnSelectYesnoPostDraw(AddonEvent type, AddonArgs args)
    {
        if (!(deathReturnPending && Player.IsDead)
            || Environment.TickCount64 > deathReturnConfirmationDeadlineMs
            || !Config.Enabled
            || !Config.ShouldAutoReturnAfterDeath
            || !BOCCHI.Data.ZoneData.IsInOccultCrescent())
        {
            return;
        }

        var addon = (AddonSelectYesno*)args.Addon.Address;
        if (addon == null
            || !addon->AtkUnitBase.IsVisible
            || addon->YesButton == null
            || !addon->YesButton->IsEnabled
            || addon->YesButton->AtkResNode == null
            || !addon->YesButton->AtkResNode->IsVisible())
        {
            return;
        }

        addon->AtkUnitBase.FireCallbackInt(0);
        deathReturnPending = false;
        Svc.Log.Info("Confirmed the timed dead-player Return request.");
    }
}
