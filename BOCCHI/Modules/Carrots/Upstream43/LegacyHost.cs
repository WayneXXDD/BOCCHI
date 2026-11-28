// Runtime adapters for the 3.6.3 host. Config remains BOCCHI.Config; no 4.x config is created.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using BOCCHI.Modules.Automator;
using BOCCHI.Modules.MobFarmer;
using BOCCHI.Modules.Treasure;
using OldAethernet = BOCCHI.Enums.Aethernet;
using OldAethernetExtensions = BOCCHI.Enums.AethernetExtensions;

namespace BOCCHI.Modules.Carrots.Upstream43;

public interface IOnUpdate { void Update(); }
public interface IOnStop { void OnStop(); }
public enum UpdateLimitMode { Milliseconds }
public sealed class UpdateLimit { public UpdateLimitMode Mode { get; init; } public int Limit { get; init; } }
public sealed class UIConfig { }
public sealed class MainWindow { }
public interface ITranslator<TContext> { string T(string key); }
public sealed class LegacyTranslator : ITranslator<MainWindow>
{
    public string T(string key) => key.EndsWith("off_left_zone", StringComparison.Ordinal)
        ? "Carrot Hunt stopped: left Occult Crescent." : key;
}
public static class BocchiChat
{
    public static void Print(IChatGui chat, UIConfig _, string message) => chat.Print("[BOCCHI] " + message);
    public static void PrintError(IChatGui chat, UIConfig _, string message) => chat.PrintError("[BOCCHI] " + message);
}

// These are live views, never serialized. All persisted values remain in their original objects.
public sealed class TreasureConfig(Config legacy)
{
    public bool DrawLineToCarrots => legacy.CarrotsConfig.DrawLineToCarrots;
    public bool CarrotHuntScoutWithoutItem => legacy.CarrotsConfig.ScoutWithoutCarrots;
    public bool LoopCarrotHunt => legacy.CarrotsConfig.RepeatCarrotHunt;
    public bool ReturnToBaseCampAfterHunt => legacy.TreasureConfig.ReturnToBaseCampAfterHunt;
    public bool UseNinjaHideOnDangerousRoutes => legacy.TreasureConfig.UseNinjaHideOnDangerousRoutes;
    public bool UseOccultSprintWhileHidden => legacy.TreasureConfig.UseOccultSprintWhileHidden;
    public int NinjaGearsetNumber => legacy.TreasureConfig.NinjaGearsetNumber;
    public int KnowledgeHideOffset => legacy.TreasureConfig.KnowledgeHideOffset;
    public float KnowledgeThreatEnterDistance => legacy.TreasureConfig.KnowledgeThreatEnterDistance;
    public float KnowledgeThreatExitDistance => legacy.TreasureConfig.KnowledgeThreatExitDistance;
}
public sealed class MovementConfig(Config legacy)
{
    public bool ShouldAutoMount => true; // 3.6.3 Carrot Hunt always auto-mounted for long travel.
    public uint PreferredMountId => legacy.MountConfig.MountRoulette ? 0 : legacy.MountConfig.Mount;
}
public interface IPlayer
{
    IPlayerCharacter? PlayerCharacter { get; }
    Vector3 Position { get; }
    bool IsBetweenAreas();
    bool IsCasting();
    Lumina.Excel.RowRef<Lumina.Excel.Sheets.ClassJob>? GetClassJob();
}
public sealed class LegacyPlayer : IPlayer
{
    public IPlayerCharacter? PlayerCharacter => Svc.Objects.LocalPlayer;
    public Vector3 Position => PlayerCharacter?.Position ?? default;
    public bool IsBetweenAreas() => Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51];
    public bool IsCasting() => PlayerCharacter?.IsCasting == true;
    public Lumina.Excel.RowRef<Lumina.Excel.Sheets.ClassJob>? GetClassJob() => PlayerCharacter?.ClassJob;
}
public static class HostExtensions
{
    public static float Distance2D(this Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
    public static float Distance(this Vector3 a, Vector3 b) => Vector3.Distance(a, b);
    public static bool Has(this IEnumerable<Dalamud.Game.ClientState.Statuses.IStatus> statuses, uint id) => statuses?.Any(s => s.StatusId == id) == true;
    public static bool IsTargetingPlayer(this IBattleNpc battle, IPlayerCharacter player) =>
        battle.TargetObjectId == player.GameObjectId || battle.TargetObjectId == player.EntityId;
}
public interface IZone
{
    ZoneId ZoneId { get; }
    ushort TerritoryType { get; }
    bool IsOccultCrescentZone();
    bool IsInBasecamp();
    List<AethernetData> GetAetherytes();
    AethernetData GetMainAetheryte();
    Vector3 GetAetherytePosition();
    List<CarrotData> GetCarrotData();
}
public interface IZoneProvider { IZone GetZone(); }
public sealed class LegacyZones : IZoneProvider
{
    private readonly IZone north = new LegacyZone(ZoneId.NorthHorn);
    private readonly IZone south = new LegacyZone(ZoneId.SouthHorn);
    private readonly IZone unknown = new LegacyZone(ZoneId.Unknown);
    public IZone GetZone() => (ZoneId)Svc.ClientState.TerritoryType switch
    { ZoneId.NorthHorn => north, ZoneId.SouthHorn => south, _ => unknown };
}
public record CarrotData(int Id, Vector3 Position, int Level);
public sealed class LegacyZone(ZoneId id) : IZone
{
    public ZoneId ZoneId => id;
    public ushort TerritoryType => (ushort)id;
    public bool IsOccultCrescentZone() => id is ZoneId.NorthHorn or ZoneId.SouthHorn;
    public bool IsInBasecamp() => IsOccultCrescentZone()
        && Svc.Objects.LocalPlayer is { } p && p.Position.Distance2D(GetMainAetheryte().Position) <= NavigationConstants.CampRadius
        && MathF.Abs(p.Position.Y - GetMainAetheryte().Destination.Y) <= 12f;
    public List<AethernetData> GetAetherytes() => id == ZoneId.NorthHorn ? NorthHornData.Aetherytes.ToList()
        : BOCCHI.Data.ZoneData.GetAethernets((uint)id).Select(a =>
        {
            var old = OldAethernetExtensions.GetData(a);
            return new AethernetData { Id=(uint)a, BaseId=old.BaseId, Position=old.Position, Destination=old.Destination };
        }).ToList();
    public AethernetData GetMainAetheryte() => GetAetherytes().First();
    public Vector3 GetAetherytePosition() => GetMainAetheryte().Position;
    public List<CarrotData> GetCarrotData() => id == ZoneId.NorthHorn ? NorthHornData.Pads.ToList()
        : BOCCHI.Data.CarrotData.Data.Select(c => new CarrotData((int)c.Id, c.Position, (int)c.Level)).ToList();
}

// Local authored + verified runtime observations. No new remote upload is enabled by this port.
public sealed class CarrotLocationSyncService(IReadOnlyList<CarrotData>? suppliedPads = null)
{
    private readonly Dictionary<ushort, List<CarrotData>> pads = [];
    public IReadOnlyList<CarrotData> GetHuntPads(IZone zone)
    {
        if (suppliedPads != null) return suppliedPads;
        if (pads.TryGetValue(zone.TerritoryType, out var result)) return result;
        result = zone.GetCarrotData();
        if (zone.ZoneId == ZoneId.NorthHorn)
        {
            // The old cache includes synthetic copies of every baked pad. Feed only
            // additional observations to the upstream correction/dedup algorithm.
            var observed = BOCCHI.Pathfinding.RuntimeNodeStore.Load("carrot", (uint)zone.ZoneId).Values
                .Where(p => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z) && p.Y > -250)
                .Where(p => !result.Any(c => Vector3.DistanceSquared(c.Position,p) <= 25f))
                .OrderBy(p=>p.X).ThenBy(p=>p.Y).ThenBy(p=>p.Z)
                .Select((p,index)=>new AcceptedCarrotLocation(index+1,zone.TerritoryType,p)).ToArray();
            result = CarrotPadCatalog.Merge(result,observed);
        }
        pads[zone.TerritoryType] = result;
        return result;
    }
}
public enum AutomationMode { CarrotHunt }
public interface IAutomationModeGuard { void EnsureExclusive(AutomationMode mode); }
public sealed class LegacyModeGuard(CarrotsModule module) : IAutomationModeGuard
{
    public void EnsureExclusive(AutomationMode mode)
    {
        if (module.TryGetModule<AutomatorModule>(out var automator)) automator?.PrepareForIndependentNavigation("Carrot Hunt 4.3");
        if (module.TryGetModule<TreasureModule>(out var treasure)) treasure?.StopHunt();
        if (module.TryGetModule<MobFarmerModule>(out var farmer)) farmer?.Farmer.DisableFarmerMode();
    }
}
public sealed class NativeAction(ActionType type, uint id)
{
    private readonly BOCCHI.ActionHelpers.Action action = new(type, id);
    public float GetRecastTime() => action.GetRecastTime();
    public bool CanCast() => action.CanCast();
    public bool Cast() => action.TryCast();
}
public static class NativeActions
{
    public static NativeAction Mount(uint id) => id == 0 ? MountRoulette : new(ActionType.Mount, id);
    public static readonly NativeAction MountRoulette = new(ActionType.GeneralAction, 9);
    public static readonly NativeAction Dismount = new(ActionType.Mount, 0);
}
public enum SupportJobId : byte { PhantomThief = 12 }
public sealed record SupportJob(SupportJobId Id);
public interface ISupportJobFactory { bool TryGetCurrent(out SupportJob job); }
public sealed class LegacySupportJobs : ISupportJobFactory
{
    public unsafe bool TryGetCurrent(out SupportJob job)
    {
        var state = PublicContentOccultCrescent.GetState();
        job = new((SupportJobId)(state == null ? 0 : state->CurrentSupportJob));
        return state != null;
    }
}
public static class PhantomActions { public static uint OccultSprint => BOCCHI.ActionHelpers.Actions.Thief.OccultSprint.Id; }
public static unsafe class OccultCrescentHelper
{
    public static bool IsStateAvailable()
    {
        var instance = PublicContentOccultCrescent.GetInstance();
        return instance != null && instance->StateLoaded && PublicContentOccultCrescent.GetState() != null;
    }
    public static bool IsAethernetUnlocked(uint placeNameId)
    {
        var module = AgentModule.Instance();
        var agent = module == null ? null : (AgentTelepotTown*)module->GetAgentByInternalId(AgentId.TelepotTown);
        if (agent == null || agent->Data == null) return true;
        ref var data = ref *agent->Data;
        var count = Math.Min((int)data.AetheryteCount, data.Entries.Length);
        for (int i=0; i<count; ++i)
            if (data.Entries[i].PlaceNameId == placeNameId)
                return !data.Entries[i].IsLocked && !data.Entries[i].IsUnusable;
        return count == 0;
    }
}
public interface ILogger<T> { void Info(string message); }
public sealed class LegacyLogger<T> : ILogger<T> { public void Info(string message) => Svc.Log.Info(message); }
public interface IPandorasBoxIpc
{
    bool IsAvailable { get; }
    bool? GetFeatureEnabledInternal(string name);
    void SetFeatureEnabledInternal(string name, bool value);
}
public sealed class LegacyPandora : IPandorasBoxIpc
{
    public bool IsAvailable => Svc.PluginInterface.InstalledPlugins.Any(p => p.InternalName == "PandorasBox" && p.IsLoaded);
    public bool? GetFeatureEnabledInternal(string name)
    {
        try { return Svc.PluginInterface.GetIpcSubscriber<string, bool?>("PandorasBox.GetFeatureEnabledInternal").InvokeFunc(name); }
        catch (Exception ex) { Svc.Log.Debug(ex, "Pandora auto-open IPC unavailable."); return null; }
    }
    public void SetFeatureEnabledInternal(string name, bool value)
    {
        try { Svc.PluginInterface.GetIpcSubscriber<string, bool, object>("PandorasBox.SetFeatureEnabledInternal").InvokeAction(name, value); }
        catch (Exception ex) { Svc.Log.Warning(ex, "Could not change Pandora auto-open state."); }
    }
}
public static class OpenTreasureCofferChain { public const float PathArrivalRange = 0.5f; }
public static class NavigationConstants
{
    public const float ReturnCost = 40f, AethernetHopCost = 50f, CampRadius = 80f, MountMinDistance = 20f;
}

public static class OccultObjectType
{
    public const uint Carrot = (uint)BOCCHI.Enums.OccultObjectType.Carrot;
    public const uint BunnyChest = (uint)BOCCHI.Enums.OccultObjectType.BunnyChest;
}

public static class CrowdsourcedPadCorrection { public const float MaxCorrectionSq = 50f * 50f; }
public static class TreasurePathing { public static bool IsUnloadAltitude(Vector3 position) => position.Y <= -250f; }
