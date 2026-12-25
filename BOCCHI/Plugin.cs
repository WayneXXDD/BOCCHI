using BOCCHI.Chains;
using BOCCHI.Data;
using BOCCHI.Modules.Automator;
using BOCCHI.Pathfinding;
using BOCCHI.Services;
using Dalamud.Game;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using ECommons;
using ECommons.DalamudServices;
using Ocelot;
using Ocelot.Chain;
using System;

namespace BOCCHI;

public sealed class Plugin : OcelotPlugin
{
    public override string Name
    {
        get => "BOCCHI 新月岛综合辅助";
    }

    public Config Config { get; }

    public override IOcelotConfig OcelotConfig
    {
        get => Config;
    }

    public static ChainQueue Chain
    {
        get => ChainManager.Get("OCH##main");
    }
    public Plugin(IDalamudPluginInterface plugin)
        : base(plugin, Module.DalamudReflector)
    {
        var configRoot = plugin.ConfigDirectory.Parent?.FullName;
        if (configRoot != null)
        {
            // Keep the BOCCHI assembly/config identity and back up the original before any migration.
            BOCCHI.Modules.Carrots.CarrotUpgradeBackup.TryEnsure(
                System.IO.Path.Combine(configRoot, "BOCCHI.json"), plugin.ConfigDirectory.FullName,
                exception => Svc.Log.Warning(exception, "Could not create the pre-carrot-upgrade backup; current settings were not changed."));
        }
        Config = plugin.GetPluginConfig() as Config ?? new Config();
        if (Config.Migrate())
        {
            plugin.SavePluginConfig(Config);
        }

        SetupLanguage(plugin);
        BocchiFont.Initialize(plugin);
        CapturingPluginLog.Install();

        AggroAvoidanceNavigation.Configure(() => Config.AggroRangeConfig);
        StuckJumpRecovery.Configure(() => Config.PathfinderConfig);

        OcelotInitialize(OcelotFeature.All);

        navigation = new NavigationService(plugin, Config.PathfinderConfig, () => IPC.GetSubscriber<Ocelot.IPC.VNavmesh>());
        ChainHelper.Initialize(this);
        manualCastPathCancel = new ManualCastPathCancel(this);
    }

    private readonly NavigationService navigation;
    private ManualCastPathCancel? manualCastPathCancel;

    private void SetupLanguage(IDalamudPluginInterface plugin)
    {
        I18N.SetDirectory(plugin.AssemblyLocation.Directory?.FullName!);
        I18N.LoadAllFromDirectory("en", "Translations/en");
        I18N.LoadAllFromDirectory("jp", "Translations/jp");
        I18N.LoadAllFromDirectory("fr", "Translations/fr");
        I18N.LoadAllFromDirectory("zh", "Translations/zh");
        I18N.LoadAllFromDirectory("tw", "Translations/tw");

        // @todo: Breakup German and uwu translation
        I18N.LoadFromFile("de", "Translations/de.json");
        I18N.LoadFromFile("uwu", "Translations/uwu.json");

        var lang = Svc.ClientState.ClientLanguage switch
        {
            ClientLanguage.French => "fr",
            ClientLanguage.German => "de",
            ClientLanguage.Japanese => "jp",
            (ClientLanguage)4 => "zh",
            _ => "tw",
        };

        I18N.SetLanguage(lang);

        var today = DateTime.Today;
        if (lang != "tw" && today is { Month: 4, Day: 1 } && Random.Shared.NextDouble() < 0.05)
        {
            I18N.SetLanguage("uwu");
        }
    }

    public override void Dispose()
    {
        manualCastPathCancel?.Dispose();
        navigation.DetachEvents();
        CapturingPluginLog.Uninstall();
        // Let activities stop their own routes while the legacy subscriber is still available.
        try { base.Dispose(); }
        finally
        {
            navigation.Dispose();
            BocchiFont.Dispose();
        }
    }

    protected override bool ShouldUpdate()
    {
        // The first outside tick creates the transition. Idle outside frames skip module lookup.
        return (ZoneData.IsInOccultCrescent() || InstanceRotationController.IsTransitionActive
                || (Config.AutomatorConfig.Enabled
                    && AutomatorStartPolicy.NeedsEntryTick(Modules.GetModule<AutomatorModule>().RunState)))
               && !(
                   Svc.Condition[ConditionFlag.BetweenAreas] ||
                   Svc.Condition[ConditionFlag.BetweenAreas51] ||
                   Svc.Condition[ConditionFlag.OccupiedInCutSceneEvent] ||
                   Svc.Condition[ConditionFlag.OccupiedInEvent] ||
                   Svc.Condition[ConditionFlag.WatchingCutscene] ||
                   Svc.Condition[ConditionFlag.WatchingCutscene78] ||
                   Svc.Objects.LocalPlayer?.IsTargetable != true
               );
    }
}
