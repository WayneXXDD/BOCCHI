using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin;
using MappingTheRealm.Ipc;
using MeshStatus = (uint TerritoryId, bool GroundReady, bool FlightReady, bool JumpsReady, bool IsBuilding, float Progress);

namespace BOCCHI.Pathfinding;

// MappingTheRealm 2.0 endpoints only. Never consume the optional vnavmesh bridge.
// Plugin build 2.0.0.0 reports IPC version 1, so check the actual call gates.
internal interface IMappingIpc
{
    bool Available { get; }
    MeshStatus Mesh();
    bool OwnsRoute();
    bool Busy();
    bool Moving();
    bool Searching();
    Vector3? Nearest(Vector3 point, float width, float height);
    Vector3? Floor(Vector3 point, bool allowUnreachable, float radius);
    Task<Vector3[]> Calculate(Vector3 start, Vector3 end, bool fly, CancellationToken cancellation);
    Task Move(Vector3 point, bool fly);
    Task Follow(Vector3[] points, bool fly);
    Task Approach(uint territory, Vector3 point, uint id, float radius);
    Task Stop();
}

internal sealed class MappingIpc(IDalamudPluginInterface plugin) : IMappingIpc
{
    private const string Prefix = "MappingTheRealm.";
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<MeshStatus> mesh = plugin.GetIpcSubscriber<MeshStatus>(Prefix + "GetMeshStatus");
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<bool> owned = plugin.GetIpcSubscriber<bool>(Prefix + "IsPathingForCaller");
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<bool> busy = plugin.GetIpcSubscriber<bool>(Prefix + "IsPathing");
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<bool> moving = plugin.GetIpcSubscriber<bool>(Prefix + "IsMoving");
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<bool> searching = plugin.GetIpcSubscriber<bool>(Prefix + "IsPathfinding");
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<Vector3, float, float, Vector3?> nearest =
        plugin.GetIpcSubscriber<Vector3, float, float, Vector3?>(Prefix + "GetNearestPointOnMesh");
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<Vector3, bool, float, Vector3?> floor =
        plugin.GetIpcSubscriber<Vector3, bool, float, Vector3?>(Prefix + "GetFloor");
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<Vector3, Vector3, bool, CancellationToken, Task<Vector3[]>> calculate =
        plugin.GetIpcSubscriber<Vector3, Vector3, bool, CancellationToken, Task<Vector3[]>>(Prefix + "CalculatePath");
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<Vector3, bool, Task> move =
        plugin.GetIpcSubscriber<Vector3, bool, Task>(Prefix + "MoveTo");
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<Vector3[], bool, Task> follow =
        plugin.GetIpcSubscriber<Vector3[], bool, Task>(Prefix + "MoveAlongPath");
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<uint, Vector3, uint, float, MovementOptions?, Task> approach =
        plugin.GetIpcSubscriber<uint, Vector3, uint, float, MovementOptions?, Task>(Prefix + "PathToInteractable");
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<Task> stop = plugin.GetIpcSubscriber<Task>(Prefix + "StopAsync");

    public bool Available => mesh.HasFunction && owned.HasFunction && busy.HasFunction && moving.HasFunction
        && searching.HasFunction && nearest.HasFunction && floor.HasFunction && calculate.HasFunction
        && move.HasFunction && follow.HasFunction && approach.HasFunction && stop.HasFunction;

    public MeshStatus Mesh() => mesh.InvokeFunc();
    public bool OwnsRoute() => owned.InvokeFunc();
    public bool Busy() => busy.InvokeFunc();
    public bool Moving() => moving.InvokeFunc();
    public bool Searching() => searching.InvokeFunc();
    public Vector3? Nearest(Vector3 point, float width, float height) => nearest.InvokeFunc(point, width, height);
    public Vector3? Floor(Vector3 point, bool allowUnreachable, float radius) => floor.InvokeFunc(point, allowUnreachable, radius);
    public Task<Vector3[]> Calculate(Vector3 start, Vector3 end, bool fly, CancellationToken cancellation)
        => calculate.InvokeFunc(start, end, fly, cancellation);
    public Task Move(Vector3 point, bool fly) => move.InvokeFunc(point, fly);
    public Task Follow(Vector3[] points, bool fly) => follow.InvokeFunc(points, fly);
    public Task Approach(uint territory, Vector3 point, uint id, float radius)
        => approach.InvokeFunc(territory, point, id, radius, new MovementOptions());
    public Task Stop() => stop.InvokeFunc();
}
