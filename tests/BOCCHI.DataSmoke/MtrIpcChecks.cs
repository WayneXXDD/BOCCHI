using System.Numerics;
using BOCCHI.Pathfinding;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using MappingTheRealm.Ipc;
using MeshStatus = (uint TerritoryId, bool GroundReady, bool FlightReady, bool JumpsReady, bool IsBuilding, float Progress);

internal static class MtrIpcChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"MTR IPC: {message}");
    }

    public static void Run()
    {
        using var cancellation = new CancellationTokenSource();
        var start = new Vector3(15, 8, -35);
        var target = new Vector3(-12, 19, 44);
        Vector3[] path = [start, target];
        MeshStatus status = (1252u, true, false, true, false, 1f);
        var route = Task.FromResult(path);
        var movement = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Independent contract from PunishXIV/MappingTheRealm 2.0.0.0, TravelHost.{NavigationEndpoints,Endpoints}.cs.
        // AuditServiceProxy is the smoke suite's DispatchProxy. No Dalamud host or IPC providers are running.
        var endpoints = new Dictionary<string, (Type Gate, object? Result, object?[] Args)>(StringComparer.Ordinal)
        {
            ["GetMeshStatus"] = (typeof(ICallGateSubscriber<MeshStatus>), status, []),
            ["IsPathingForCaller"] = (typeof(ICallGateSubscriber<bool>), false, []),
            ["IsPathing"] = (typeof(ICallGateSubscriber<bool>), true, []),
            ["IsMoving"] = (typeof(ICallGateSubscriber<bool>), false, []),
            ["IsPathfinding"] = (typeof(ICallGateSubscriber<bool>), true, []),
            ["GetNearestPointOnMesh"] = (typeof(ICallGateSubscriber<Vector3, float, float, Vector3?>), target, [start, 3f, 8f]),
            ["GetFloor"] = (typeof(ICallGateSubscriber<Vector3, bool, float, Vector3?>), null, [target, true, 4f]),
            ["CalculatePath"] = (typeof(ICallGateSubscriber<Vector3, Vector3, bool, CancellationToken, Task<Vector3[]>>),
                route, [start, target, false, cancellation.Token]),
            ["MoveTo"] = (typeof(ICallGateSubscriber<Vector3, bool, Task>), movement.Task, [target, true]),
            ["MoveAlongPath"] = (typeof(ICallGateSubscriber<Vector3[], bool, Task>), movement.Task, [path, false]),
            ["PathToInteractable"] = (typeof(ICallGateSubscriber<uint, Vector3, uint, float, MovementOptions, Task>),
                movement.Task, [status.TerritoryId, target, 97u, 2.5f, new MovementOptions
                {
                    StayInZone = true, QueueIfBusy = false, ReplaceOwnRoute = false, UseMount = false,
                    UseFlight = false, UseSprint = false, LandAndDismount = false, UseAetherytes = false,
                    UseAethernet = false, UseWarps = false, UseChocoboPorter = false,
                }]),
            ["StopAsync"] = (typeof(ICallGateSubscriber<Task>), Task.CompletedTask, []),
        };

        var subscriptions = new HashSet<string>(StringComparer.Ordinal);
        var calls = new List<string>();
        string? missing = null;
        var plugin = (IDalamudPluginInterface)AuditServiceProxy.Create(typeof(IDalamudPluginInterface), (method, args) =>
        {
            const string prefix = "MappingTheRealm.";
            if (method.Name != nameof(IDalamudPluginInterface.GetIpcSubscriber) || args is not [string name]
                || !name.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidOperationException($"Unexpected plugin access: {method.Name} {args?.FirstOrDefault()}");
            var key = name[prefix.Length..];
            Check(endpoints.TryGetValue(key, out var contract) && method.ReturnType == contract.Gate, $"Unexpected gate {name} or signature.");
            Check(subscriptions.Add(key), $"Duplicate subscription to {name}.");
            return AuditServiceProxy.Create(method.ReturnType, (member, values) =>
            {
                if (member.Name == "get_HasFunction") return key != missing;
                Check(member.Name == "InvokeFunc" && key != missing, $"Invalid call to {name}.");
                Check((values ?? []).SequenceEqual(contract.Args), $"Argument mismatch on {name}.");
                calls.Add(key);
                return contract.Result;
            });
        });

        var ipc = new MappingIpc(plugin);
        Check(subscriptions.SetEquals(endpoints.Keys) && ipc.Available, "Complete native endpoint set required.");
        foreach (var key in endpoints.Keys)
        {
            missing = key;
            Check(!ipc.Available, $"Unloaded {key} must disable the provider.");
            missing = null;
            Check(ipc.Available, $"Restoring {key} must restore availability.");
        }
        Check(calls.Count == 0, "Availability checks must not run any navigation command.");
        Check(ipc.Mesh() == status && !ipc.OwnsRoute() && ipc.Busy() && !ipc.Moving() && ipc.Searching(),
            "Mesh, other caller's route and local motion states must stay distinct.");
        Check(ipc.Nearest(start, 3f, 8f) == target && ipc.Floor(target, true, 4f) == null, "Mesh projection or floor miss mismatch.");
        Check(ipc.Calculate(start, target, false, cancellation.Token) == route, "Return the original path query task.");
        Check(ipc.Move(target, true) == movement.Task && ipc.Follow(path, false) == movement.Task
              && ipc.Approach(status.TerritoryId, target, 97u, 2.5f) == movement.Task,
            "Preserve pending movement tasks and local-only approach options.");
        Check(ipc.Stop().IsCompletedSuccessfully, "Expected the asynchronous stop endpoint.");
        movement.SetResult();
        Check(calls.SequenceEqual(endpoints.Keys), "Each wrapper must invoke its own channel exactly once.");
        Console.WriteLine("MTR 2.0 native IPC signatures, endpoint loss, ownership, movement and stop passed.");
    }
}
