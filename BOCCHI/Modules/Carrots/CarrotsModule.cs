using Ocelot.Modules;
using Ocelot.Windows;
using System.Collections.Generic;

using Ocelot.IPC;

namespace BOCCHI.Modules.Carrots;

[OcelotModule(1004, 2)]
public class CarrotsModule(Plugin plugin, Config config) : Module(plugin, config)
{
    public override CarrotsConfig Config
    {
        get => PluginConfig.CarrotsConfig;
    }

    public override bool ShouldUpdate
    {
        get => true;
    }

    public override bool ShouldInitialize
    {
        get => true;
    }

    public override bool IsEnabled
    {
        get => Config.IsPropertyEnabled(nameof(Config.Enabled));
    }

    private readonly CarrotsTracker tracker = new();

    private CarrotHunt hunter = null!;
    private Carrot43Runtime? fullHunter;
    private bool UseFullHunter => BOCCHI.Data.ZoneData.IsInNorthHorn();
    private Carrot43Runtime FullHunter => fullHunter ??= new(this);

    public List<Carrot> carrots
    {
        get => tracker.carrots;
    }

    public bool OwnsDeathRecovery => fullHunter?.HandlesDeathRecovery == true;

    public bool IsHuntRunning => fullHunter?.Core.Running == true || hunter?.IsRunning == true;

    public bool IsHuntPaused => fullHunter?.Core.Paused == true || hunter?.IsPaused == true;

    public bool OwnsNavigation => fullHunter?.OwnsNavigation == true || IsHuntRunning || hunter?.IsCombatDefenseRunning == true || hunter?.IsNavigationRecoveryRunning == true;

    public bool PauseHunt(string reason)
    {
        return fullHunter?.Core.Running == true ? fullHunter.Pause() : hunter?.Pause(reason) == true;
    }

    public bool ResumeHunt()
    {
        return fullHunter?.Core.Running == true ? fullHunter.Resume() : hunter?.Resume() == true;
    }

    private readonly Panel panel = new();

    private readonly Radar radar = new();

    public override void PostInitialize()
    {
        hunter = new CarrotHunt(this);
    }

    public override void Update(UpdateContext context)
    {
        tracker.Tick(context.Framework);
        if (BOCCHI.Data.ZoneData.IsInNorthHorn())
        {
            FullHunter.Tick();
        }

        if (BOCCHI.Data.ZoneData.IsInSouthHorn())
        {
            hunter.Update();
        }
    }

    public override void Render(RenderContext context)
    {
        radar.Draw(context.ForModule(this));
    }

    public override bool RenderMainUi(RenderContext context)
    {
        panel.Draw(this);

        if (Config.ShouldEnableCarrotHunt && BOCCHI.Data.ZoneData.IsInOccultCrescent())
        {
            if (UseFullHunter) FullHunter.Draw();
            else hunter.Draw(this);
        }

        return true;
    }

    public override void OnTerritoryChanged(uint id)
    {
        // In-zone Return/aethernet reloads must not discard the upstream travel phase.
        if (id == BOCCHI.Data.ZoneData.NORTHHORN && fullHunter?.Core.Running == true)
        {
            tracker.Reset();
            return;
        }
        StopHunt();
        tracker.Reset();
    }

    public void StopHunt()
    {
        fullHunter?.Stop();
        hunter?.ReleaseCombatDefense();
        hunter?.Stop();
    }

    public void StopHuntForDeath()
    {
        if (fullHunter?.SuspendForDeath() == true) return;
        if (hunter?.PauseForDeath() != true) StopHunt();
    }

    public bool TryStartHunt(out string error)
    {
        error = string.Empty;
        if (!BOCCHI.Data.ZoneData.IsInOccultCrescent())
        {
            error = "胡萝卜猎手只能在南部或北部新月岛内启动。";
            return false;
        }

        if (!TryGetIPCSubscriber<VNavmesh>(out var navigation)
            || navigation == null
            || !navigation.IsReady())
        {
            error = "vnavmesh 尚未准备完成。";
            return false;
        }

        if (!TryGetIPCSubscriber<Lifestream>(out var lifestream)
            || lifestream == null
            || !lifestream.IsReady())
        {
            error = "Lifestream 尚未准备完成。";
            return false;
        }

        Config.EnableCarrotHunt = true;
        PluginConfig.Save();
        if (UseFullHunter)
        {
            if (FullHunter.Start()) return true;
            error = "Carrot Hunt could not start. Check Fortune Carrots and vnavmesh readiness.";
            return false;
        }
        hunter.Start();
        return true;
    }

    public override void Dispose()
    {
        StopHunt();
        base.Dispose();
    }
}
