using System;
using System.Linq;
using BOCCHI.Modules.Automator;
using BOCCHI.Modules.Carrots.Upstream43;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using ECommons.DalamudServices;
using Ocelot;
using Core = BOCCHI.Modules.Carrots.Upstream43.CarrotHunterService;

namespace BOCCHI.Modules.Carrots;

// This facade is the only North Horn entry point. The 3.6.3 hunter remains South-Horn-only.
public sealed class Carrot43Runtime
{
    private static string SafetyLabel(CarrotSafetyPhase phase) => phase switch
    {
        CarrotSafetyPhase.Retreating => "安全狀態: 撤退中",
        CarrotSafetyPhase.Settling => "安全狀態: 等待脫戰",
        CarrotSafetyPhase.Dead => "安全狀態: 等待復活",
        CarrotSafetyPhase.Reviving => "安全狀態: 復活中",
        _ => "安全狀態: 待機"
    };

    private static string HuntLabel(CarrotHuntPhase phase) => phase switch
    {
        CarrotHuntPhase.Pathing => "胡蘿蔔搜尋: 尋路中",
        CarrotHuntPhase.UsingItem => "胡蘿蔔搜尋: 使用道具",
        CarrotHuntPhase.WaitingForBunny => "胡蘿蔔搜尋: 等待兔子",
        CarrotHuntPhase.OpeningBunny => "胡蘿蔔搜尋: 與兔子互動",
        CarrotHuntPhase.ApproachingAetheryte => "胡蘿蔔搜尋: 前往水晶",
        CarrotHuntPhase.Teleporting => "胡蘿蔔搜尋: 傳送中",
        CarrotHuntPhase.Returning => "胡蘿蔔搜尋: 返回中",
        _ => "胡蘿蔔搜尋: 待機"
    };

    public Core Core { get; }
    private readonly CarrotsModule module;
    private readonly LegacyNavigation navigation;
    private readonly Upstream43.CarrotTracker tracker;
    private readonly OutrunTimer outrun = new();
    private long nextScan;
    private bool defending;
    private bool startedRotation;
    private AiType? startedAi;
    private long nextDefense;
    private readonly CarrotSafetyController safety;
    private readonly SafetyHost safetyHost;
    public bool HandlesDeathRecovery => Core.Running;
    public bool OwnsNavigation => Core.Running || navigation.Draining;
    public bool Defending => defending;
    public bool IsDraining => navigation.Draining;

    public Carrot43Runtime(CarrotsModule module)
    {
        this.module = module;
        var config = module.PluginConfig;
        var treasure = new Upstream43.TreasureConfig(config);
        var player = new LegacyPlayer();
        var zones = new LegacyZones();
        navigation = new LegacyNavigation(module);
        Core? core = null;
        tracker = new Upstream43.CarrotTracker(Svc.Objects, player, zones, treasure, () => core!);
        var ninja = new Upstream43.NinjaHideAssist(player, Svc.Condition, new LegacySupportJobs(), Svc.Log);
        core = new Core(tracker, treasure, new UIConfig(), new MovementConfig(config),
            player, Svc.Condition, Svc.Objects, navigation, navigation, zones,
            new LegacyModeGuard(module), new LegacyChains(), new LegacyChainManager(),
            navigation, Svc.GameGui, Svc.Chat, Svc.Log, new LegacyTranslator(),
            new PandoraAutoOpenHold(new LegacyPandora(), new LegacyLogger<PandoraAutoOpenHold>()),
            ninja, new CarrotLocationSyncService(), new LegacyGameActions());
        Core = core;
        safetyHost = new SafetyHost(this);
        safety = new CarrotSafetyController(safetyHost);
    }
    public bool Start()
    {
        if (Core.Running) return true;
        safety.Cancel();
        navigation.ResetFailure();
        tracker.Update();
        Core.Toggle();
        return Core.Running;
    }
    public void Tick()
    {
        PhantomJobChangeGate.Track(Svc.Condition[ConditionFlag.InCombat]);
        BOCCHI.Pathfinding.StuckJumpRecovery.SetCarrotNavigation(Core.Running && !Core.Paused);
        navigation.Tick();
        if (navigation.Failed) { Stop(); return; }
        var now = Environment.TickCount64;
        if (now >= nextScan) { nextScan=now+250; tracker.Update(); }
        if (!Core.Running) { safety.Cancel(); ReleaseDefense(); outrun.Reset(); return; }
        var player = Svc.Objects.LocalPlayer;
        var settings = module.Config;
        if (settings.FleeInsteadOfFight && defending) { ReleaseDefense(); Core.Resume(); outrun.Reset(); }
        var frame = new CarrotSafetyFrame(Core.Running, Core.Paused,
            Svc.Condition[ConditionFlag.Unconscious] || player?.IsDead == true,
            player == null || Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51],
            Svc.Condition[ConditionFlag.InCombat], Svc.Condition[ConditionFlag.Mounted], player?.Position ?? default,
            player == null ? [] : BOCCHI.TargetHelper.Enemies
                .Where(e => e.TargetObjectId == player.GameObjectId || e.TargetObjectId == player.EntityId)
                .Select(e => e.Position).ToArray(), new LegacyZones().GetZone().GetMainAetheryte().Destination,
            player is { IsTargetable: true, IsCasting: false });
        if (safety.Update(frame, new(settings.FleeInsteadOfFight, settings.AutoReturnOnCarrotDeath,
                settings.CarrotDeathReturnSeconds, settings.ResumeCarrotAfterDeath)))
        {
            safetyHost.TryConfirmReturn();
            return;
        }
        if (HandleDefense()) return;
        Core.Update();
    }
    private bool HandleDefense()
    {
        bool inCombat = Svc.Condition[ConditionFlag.InCombat];
        bool chased = outrun.Update(inCombat, DateTimeOffset.UtcNow);
        if (defending)
        {
            if (!inCombat)
            {
                ReleaseDefense();
                Core.ResumeAfterCombat(); // Upstream resumes the same leg, not a fresh full tour.
                return false;
            }
            navigation.Stop();
            TickDefense();
            return true;
        }
        if (module.Config.FleeInsteadOfFight || !chased || Core.Paused) return false;
        // Same 10-second outrun grace as upstream HuntSelfDefenceService.
        // This fork keeps its existing BossMod/BMR + optional PromeRotation integration.
        defending=true;
        Core.Pause();
        TickDefense();
        return true;
    }
    private void TickDefense()
    {
        if (Environment.TickCount64 < nextDefense) return;
        nextDefense=Environment.TickCount64+500;
        var player=Svc.Objects.LocalPlayer;
        if (player == null || player.IsDead) return;
        if (Upstream43.DismountAssist.TryDismount(Svc.Condition)) return;
        var attacker=CarrotCombatTargets.FindAttacker(player.GameObjectId, player.Position,
            BOCCHI.TargetHelper.Enemies, Svc.Targets.Target?.GameObjectId);
        if (attacker != null) Svc.Targets.Target=attacker;
        var config=module.PluginConfig.AutomatorConfig;
        if (startedAi == null && config.ShouldToggleAiProvider)
        {
            var name=config.AiProvider == AiType.BMR ? "BossModReborn" : "BossMod";
            if (Svc.PluginInterface.InstalledPlugins.Any(p=>p.IsLoaded && p.InternalName==name))
            { config.AiProvider.On(); startedAi=config.AiProvider; }
        }
        if (!startedRotation && PromeRotationController.IsLoaded && !PromeRotationController.IsRunning())
        { PromeRotationController.StartWithoutAutoPull(); startedRotation=true; }
    }
    private void ReleaseDefense()
    {
        defending=false; nextDefense=0;
        if (startedAi is { } ai) { startedAi=null; ai.Off(); }
        if (startedRotation) { startedRotation=false; PromeRotationController.Stop(); }
    }
    public bool Pause()
    {
        if (!Core.Running) return false;
        safety.Cancel(); ReleaseDefense(); outrun.Reset();
        Core.Pause(); return true;
    }
    public bool Resume()
    {
        if (!Core.Running || !Core.Paused) return false;
        safety.Cancel(); ReleaseDefense(); outrun.Reset();
        Core.Resume(); return true;
    }
    public bool SuspendForDeath()
    {
        if (!Core.Running) return false;
        if (defending) { ReleaseDefense(); Core.Resume(); }
        outrun.Reset();
        Core.SuspendForDeath();
        return true;
    }
    public void Stop()
    {
        safety.Cancel(); ReleaseDefense(); outrun.Reset(); Core.OnStop();
        BOCCHI.Pathfinding.StuckJumpRecovery.SetCarrotNavigation(false);
    }
    public void Draw()
    {
        ImGui.TextUnformatted(module.T("panel.hunt.title"));
        if (ImGui.Button(Core.Running ? I18N.T("generic.label.stop") : I18N.T("generic.label.start")))
        {
            if (Core.Running) Stop();
            else if (!module.TryStartHunt(out var error)) Svc.Chat.PrintError(error);
        }
        if (!Core.Running) return;
        ImGui.SameLine();
        bool manualPause = Core.Paused && !safety.Holding && !defending;
        if (ImGui.Button(manualPause ? I18N.T("hunter.resume") : I18N.T("hunter.pause")))
        { if (manualPause) Resume(); else Pause(); }
        if (!Core.Paused)
        {
            ImGui.SameLine();
            if (ImGui.Button(I18N.T("hunter.recalculate.label"))) Core.Recalculate();
        }
        if (safety.Phase != CarrotSafetyPhase.Idle) ImGui.TextUnformatted($"{SafetyLabel(safety.Phase)}");
        ImGui.TextUnformatted($"{HuntLabel(Core.Phase)} | {Core.Elapsed:mm\\:ss} | Fortune Carrot: {Core.FortuneCarrotsRemaining}");
    }

    private sealed class SafetyHost(Carrot43Runtime owner) : ICarrotSafetyHost
    {
        public void PauseSearch()
        {
            owner.ReleaseDefense(); owner.outrun.Reset();
            owner.Core.Pause();
        }
        public void ResumeSearch(System.Numerics.Vector3? danger)
        {
            owner.outrun.Reset();
            owner.Core.Resume();
            if (danger is { } position) owner.Core.ResumeAfterEscape(position);
        }
        public void SuspendForDeath() => owner.SuspendForDeath();
        public void StopMovement() => owner.navigation.Stop();
        public bool NavigationBusy => owner.navigation.IsRunning() || owner.navigation.IsPathfinding();
        public bool NavigationReady => owner.navigation.IsNavmeshReady() && !owner.navigation.Draining;
        public void MoveTo(System.Numerics.Vector3 destination) =>
            owner.navigation.PathfindAndMoveCloseTo(destination, false, 2f);
        public System.Numerics.Vector3? FindEscapeExtension(System.Numerics.Vector3 position,
            System.Collections.Generic.IReadOnlyList<System.Numerics.Vector3> attackers, System.Numerics.Vector3 lastDanger,
            System.Collections.Generic.IReadOnlyList<System.Numerics.Vector3> blocked)
        {
            var threat = attackers.Count > 0
                ? attackers.OrderBy(p => System.Numerics.Vector3.DistanceSquared(position,p)).First() : lastDanger;
            var direction = position - threat; direction.Y = 0;
            if (direction.LengthSquared() < 1f) direction = System.Numerics.Vector3.UnitX;
            direction = System.Numerics.Vector3.Normalize(direction);
            System.Numerics.Vector3? best = null;
            float bestScore = float.MinValue;
            try
            {
                // Official vnavmesh mesh projection API; the move itself still requests a full path.
                var query = Svc.PluginInterface.GetIpcSubscriber<System.Numerics.Vector3, float, float,
                    System.Numerics.Vector3?>("vnavmesh.Query.Mesh.NearestPoint");
                foreach (float angle in new[] { 0f, 0.55f, -0.55f, 1.1f, -1.1f })
                {
                    float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
                    var heading = new System.Numerics.Vector3(direction.X*cos-direction.Z*sin, 0, direction.X*sin+direction.Z*cos);
                    var projected = query.InvokeFunc(position+heading*45f, 10f, 8f);
                    if (projected is not { } point || MathF.Abs(point.Y-position.Y)>10f
                        || System.Numerics.Vector3.DistanceSquared(point,position)<225f) continue;
                    if (blocked.Any(p => System.Numerics.Vector3.DistanceSquared(point,p)<100f)) continue;
                    float clearance = attackers.Count > 0
                        ? attackers.Min(p => System.Numerics.Vector3.DistanceSquared(p,point))
                        : System.Numerics.Vector3.DistanceSquared(threat,point);
                    float current = attackers.Count > 0
                        ? attackers.Min(p => System.Numerics.Vector3.DistanceSquared(p,position))
                        : System.Numerics.Vector3.DistanceSquared(threat,position);
                    if (clearance <= current + 100f) continue;
                    if (clearance > bestScore) { bestScore=clearance; best=point; }
                }
            }
            catch (Exception ex)
            {
                if (ECommons.Throttlers.EzThrottler.Throttle("CarrotSafety.MeshQuery",30000))
                    Svc.Log.Warning(ex,"Carrot retreat mesh query unavailable; using recorded travel/camp route.");
            }
            return best;
        }
        public void Sprint()
        {
            if (BOCCHI.ActionHelpers.Actions.Sprint.CanCast())
                BOCCHI.ActionHelpers.Actions.Sprint.TryCast();
        }
        public void SuppressCombat()
        {
            // Only disable combat controllers during this North Horn retreat.
            foreach (var entry in new[] { (AiType.BMR, "BossModReborn"), (AiType.VBM, "BossMod") })
                if (Svc.PluginInterface.InstalledPlugins.Any(p => p.IsLoaded && p.InternalName == entry.Item2))
                    entry.Item1.Off();
            if (PromeRotationController.IsLoaded && PromeRotationController.IsRunning())
                PromeRotationController.Stop();
            if (Svc.Targets.Target is Dalamud.Game.ClientState.Objects.Types.IBattleNpc enemy
                && BOCCHI.TargetHelper.Enemies.Any(e => e.GameObjectId == enemy.GameObjectId))
                Svc.Targets.Target = null;
        }
        public unsafe bool RequestDeathReturn()
        {
            if (!owner.Core.Running || !BOCCHI.Data.ZoneData.IsInNorthHorn()
                || owner.navigation.Draining || Svc.Objects.LocalPlayer?.IsDead != true) return false;
            var dialog = Svc.GameGui.GetAddonByName<FFXIVClientStructs.FFXIV.Client.UI.AddonSelectYesno>("SelectYesno");
            if (dialog != null && dialog->AtkUnitBase.IsVisible) return false;
            var accepted = BOCCHI.ActionHelpers.Actions.Return.TryCast();
            BOCCHI.Chains.ReturnRequestLedger.RecordRequest(Environment.TickCount64);
            Svc.Log.Info($"Carrot hunt: requested dead-player Return; accepted={accepted}.");
            // UseAction may return false while opening its confirmation.
            return true;
        }
        public unsafe void TryConfirmReturn()
        {
            if (!owner.Core.Running || !BOCCHI.Data.ZoneData.IsInNorthHorn()
                || !owner.module.Config.AutoReturnOnCarrotDeath
                || !owner.safety.CanConfirmReturn(Svc.Objects.LocalPlayer?.IsDead == true)) return;
            var dialog = Svc.GameGui.GetAddonByName<FFXIVClientStructs.FFXIV.Client.UI.AddonSelectYesno>("SelectYesno");
            if (dialog == null || !dialog->AtkUnitBase.IsVisible
                || dialog->AtkUnitBase.AtkValuesCount <= 7 || dialog->AtkUnitBase.AtkValues == null
                || dialog->AtkUnitBase.AtkValues[7].Type != FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.Int
                || dialog->AtkUnitBase.AtkValues[7].Int != -1
                || dialog->YesButton == null || !dialog->YesButton->IsEnabled
                || dialog->YesButton->AtkResNode == null || !dialog->YesButton->AtkResNode->IsVisible()) return;
            owner.safety.ConfirmedReturn();
            BOCCHI.Chains.ReturnRequestLedger.RecordConfirmation(Environment.TickCount64);
            dialog->AtkUnitBase.FireCallbackInt(0);
            Svc.Log.Info("Carrot hunt: confirmed its dead-player Return request.");
        }
        public void Log(string message) => Svc.Log.Info(message);
    }
}
