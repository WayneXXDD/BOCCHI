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
    }
    public bool Start()
    {
        if (Core.Running) return true;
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
        if (!Core.Running) { ReleaseDefense(); outrun.Reset(); return; }
        if (Svc.Condition[ConditionFlag.Unconscious] || Svc.Objects.LocalPlayer?.IsDead == true)
        {
            SuspendForDeath();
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
        if (!chased || Core.Paused) return false;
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
        if (!Core.Running || Core.Paused) return false;
        Core.Pause(); return true;
    }
    public bool Resume()
    {
        if (!Core.Running || !Core.Paused || defending) return false;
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
        ReleaseDefense(); outrun.Reset(); Core.OnStop();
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
        if (ImGui.Button(Core.Paused ? I18N.T("hunter.resume") : I18N.T("hunter.pause")))
        { if (Core.Paused) Resume(); else Pause(); }
        if (!Core.Paused)
        {
            ImGui.SameLine();
            if (ImGui.Button(I18N.T("hunter.recalculate.label"))) Core.Recalculate();
        }
        ImGui.TextUnformatted($"Carrot Hunt 4.3: {Core.Phase} | {Core.Elapsed:mm\\:ss} | Fortune Carrot: {Core.FortuneCarrotsRemaining}");
    }
}
