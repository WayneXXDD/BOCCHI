using BOCCHI.Pathfinding;
using Ocelot;
using Ocelot.Config.Attributes;
using Ocelot.Config.Handlers;
using Ocelot.Modules;

namespace BOCCHI.Modules.Pathfinder;

[Text("config.text")]
public class PathfinderConfig : ModuleConfig
{
    [Enum(typeof(NavigationPreference), nameof(NavigationPreferenceProvider))]
    public NavigationPreference NavigationProvider { get; set; } = NavigationPreference.Auto;

    [FloatRange(50f, 500f)] public float ReturnCost { get; set; } = 300f;

    [FloatRange(10f, 500f)] public float TeleportCost { get; set; } = 50f;

    [FloatRange(10f, 100f)]
    [RangeIndicator(0.9f, 0.1f, 0.6f)]
    public float DetectionRange { get; set; } = 75f;

    [IntRange(1, 40)][Experimental] public int MaxLevel { get; set; } = 40;

    [Checkbox]
    [Label("modules.pathfinder.config.stuck_jump_recovery.label")]
    [Tooltip("modules.pathfinder.config.stuck_jump_recovery.tooltip")]
    public bool StuckJumpRecovery { get; set; } = true;

    public bool ShouldUseStuckJumpRecovery
    {
        get => IsPropertyEnabled(nameof(StuckJumpRecovery));
    }

    [Checkbox]
    [Label("modules.pathfinder.config.cancel_pathing_on_manual_cast.label")]
    [Tooltip("modules.pathfinder.config.cancel_pathing_on_manual_cast.tooltip")]
    public bool CancelPathingOnManualCast { get; set; } = true;
}

public sealed class NavigationPreferenceProvider : EnumProvider<NavigationPreference>
{
    public override string GetLabel(NavigationPreference item) => item switch
    {
        NavigationPreference.Auto => I18N.T("modules.pathfinder.config.navigation_provider.options.auto"),
        NavigationPreference.MappingTheRealm => "MappingTheRealm 2.0",
        NavigationPreference.Vnavmesh => "vnavmesh",
        _ => item.ToString(),
    };
}
