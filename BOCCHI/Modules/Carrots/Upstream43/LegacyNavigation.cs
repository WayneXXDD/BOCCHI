using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using BOCCHI.Chains;
using ECommons.DalamudServices;
using Ocelot.Chain;
using OldChain = Ocelot.Chain.Chain;
using OldAethernet = BOCCHI.Enums.Aethernet;
using OldAethernetExtensions = BOCCHI.Enums.AethernetExtensions;
using Dalamud.Plugin.Services;
using Dalamud.Game.ClientState.Conditions;

namespace BOCCHI.Modules.Carrots.Upstream43;

public interface IVNavmeshIpc
{
    bool IsAvailable();
    bool IsNavmeshReady();
    bool IsPathfinding();
    bool IsRunning();
    void PathfindAndMoveCloseTo(Vector3 target, bool fly, float radius);
    void Stop();
}
public interface IPathfinder { void Stop(); }
public interface ILifestreamIpc { }
public sealed class LegacyNavigation(Func<bool> openingBunny) : IVNavmeshIpc, IPathfinder, ILifestreamIpc
{
    private readonly CarrotNavigationRecovery recovery = new(
        callback => { _ = Svc.Framework.RunOnTick(callback); },
        ex => Svc.Log.Warning(ex, "Carrot 4.3 navigation cancellation failed."));
    private Vector3? target;
    private float radius;
    private NavigationClient Nav => NavigationService.Current;
    public bool Draining => recovery.IsDraining;
    public bool Failed => recovery.HasFailed;
    public bool IsAvailable() => NavigationService.TryGet(out var v) && v != null;
    public bool IsNavmeshReady() => IsAvailable() && Nav.IsReady() && !recovery.HasFailed;
    public bool IsPathfinding() => recovery.IsDraining || Nav.IsPathfinding();
    public bool IsRunning() => Nav.IsRunning() || Nav.IsSimpleMoveInProgress();
    public void PathfindAndMoveCloseTo(Vector3 destination, bool fly, float arrival)
    {
        if (!IsNavmeshReady() || recovery.IsDraining) return;
        target = destination;
        radius = Math.Max(0.1f, arrival);
        if (Nav.Mapping != null && openingBunny()
            && BOCCHI.Pathfinding.InteractionApproach.Unique(OccultObjectType.BunnyChest, destination)
            && Nav.Approach(destination, OccultObjectType.BunnyChest, HuntDistances.BunnyInteractRadius))
            return;
        Nav.PathfindAndMoveTo(destination, fly);
    }
    public void ResetFailure() => recovery.ResetFailure();
    public void Tick()
    {
        if (target is { } t && Svc.Objects.LocalPlayer is { } p
            && p.Position.Distance2D(t) <= radius && HuntDistances.IsSameFloor(p.Position, t))
            Stop();
    }
    public void Stop()
    {
        target = null;
        if (IsAvailable()) recovery.Stop(Nav);
    }
}
public sealed record ChainResult(bool IsSuccess);
public sealed class AethernetTeleportChain { }
public sealed class ChainPlan(string name)
{
    public string Name { get; } = name;
    public uint? Destination { get; private set; }
    public bool ReturnToCamp { get; set; }
    public ChainPlan Then<TRecipe, TArg>(TArg argument)
    {
        if (typeof(TRecipe) != typeof(AethernetTeleportChain) || argument is not uint id)
            throw new NotSupportedException("Unsupported carrot travel recipe.");
        Destination = id;
        return this;
    }
}
public interface IChainFactory { ChainPlan Create(string name); }
public sealed class LegacyChains : IChainFactory { public ChainPlan Create(string name) => new(name); }
public interface IChainManager
{
    Task<ChainResult> Manage(ChainPlan chain);
    void CancelWhere(Func<string, bool> predicate);
}
// A dedicated old-Ocelot queue isolates cancellation from unrelated plugin work.
public sealed class LegacyChainManager
    : IChainManager
{
    // Ocelot removes empty queues after idle time. Resolve the registered queue
    // at each submission/cancellation, like Plugin.Chain and Hunter.StepProcessor.
    private ChainQueue Queue => ChainManager.Get("BOCCHI##Carrot43");
    private readonly List<Work> pending = [];
    private sealed class Work(ChainPlan plan)
    {
        public ChainPlan Plan { get; } = plan;
        public bool Cancelled;
        public TaskCompletionSource<ChainResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    public Task<ChainResult> Manage(ChainPlan plan)
    {
        var work = new Work(plan);
        pending.Add(work);
        Queue.Submit(() =>
        {
            try
            {
                if (work.Cancelled) return OldChain.Create(plan.Name).OnFinally(() => Finish(work, false)).DisposeWhenFinished();
                Func<OldChain> factory;
                Func<bool> succeeded;
                if (plan.ReturnToCamp)
                {
                    var recipe = ChainHelper.ReturnChain(new ReturnChainConfig
                    { ApproachAetheryte = true, ForceReturn = true, SkipReturnAtLanding = true, StopCheck = () => work.Cancelled });
                    factory = recipe.Factory(); succeeded = () => recipe.Succeeded;
                }
                else if (plan.Destination is { } destination)
                {
                    var recipe = ChainHelper.TeleportChain((OldAethernet)destination, mountAfterTeleport: false, stopCheck: () => work.Cancelled);
                    factory = recipe.Factory(); succeeded = () => recipe.Succeeded;
                }
                else throw new InvalidOperationException("Carrot travel plan is empty.");
                Svc.Log.Info($"Carrot hunt: starting travel {plan.Name}.");
                // The existing host handles Global Return confirmation and Lifestream IPC.
                return factory().OnFinally(() => Finish(work, !work.Cancelled && succeeded()));
            }
            catch (Exception ex)
            {
                Svc.Log.Warning(ex, "Could not create carrot travel chain.");
                Finish(work, false);
                return OldChain.Create(plan.Name).DisposeWhenFinished();
            }
        });
        return work.Completion.Task;
    }
    private void Finish(Work work, bool success)
    {
        pending.Remove(work);
        work.Completion.TrySetResult(new ChainResult(success));
    }
    public void CancelWhere(Func<string, bool> predicate)
    {
        var selected = pending.Where(w => predicate(w.Plan.Name)).ToArray();
        if (selected.Length == 0) return;
        foreach (var work in selected) work.Cancelled = true;
        // Only carrot-owned travel is ever enqueued here.
        Queue.Abort();
        foreach (var work in selected) Finish(work, false);
    }
}
public static class ReturnToBaseCamp
{
    public static ChainPlan Append(ChainPlan chain, IZoneProvider zones, ICondition conditions,
        IGameGui gui, IPathfinder pathfinder, IVNavmeshIpc vnav)
    {
        chain.ReturnToCamp = true;
        return chain;
    }
}
public static class AethernetNavigation
{
    public const float PathfindArrivalRadius = 0.5f, PathfindArrivalSlack = 0.35f;
    public static Vector3 GetInteractPosition(this AethernetData data) => data.Destination != Vector3.Zero ? data.Destination : data.Position;
    public static Vector3 GetCampStandOffPosition(this AethernetData data, Vector3? from = null)
    {
        var interact = data.GetInteractPosition();
        var direction = (from ?? interact) - data.Position;
        direction.Y = 0;
        if (direction.LengthSquared() < 0.25f) { direction = interact-data.Position; direction.Y=0; }
        if (direction.LengthSquared() < 0.25f) direction = Vector3.UnitX;
        var ring = data.Position + Vector3.Normalize(direction) * Math.Max(2f, data.DeadRadius);
        return new(ring.X, interact.Y, ring.Z);
    }
    public static bool IsWithinLifestreamRange(this IZone zone, Vector3 position) =>
        zone.GetAetherytes().Any(a => position.Distance2D(a.Position) <= Math.Max(2f,a.DeadRadius)+PathfindArrivalRadius);
}
public static class AetheryteApproach
{
    public static bool IsReadyForLifestream(IZone zone, ILifestreamIpc _, Vector3 position) => zone.IsWithinLifestreamRange(position);
    public static bool IsAlreadyAtAetheryte(AethernetData? data, Vector3 position) => data != null
        && (position.Distance2D(data.Position) <= 12f || position.Distance2D(data.GetInteractPosition()) <= 12f);
}
