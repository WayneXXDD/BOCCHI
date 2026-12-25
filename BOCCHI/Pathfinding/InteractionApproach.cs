using System.Numerics;
using ECommons.DalamudServices;

namespace BOCCHI.Pathfinding;

// PathToInteractable accepts a BaseId, not a GameObjectId. Give MTR a target
// only when there is exactly one live match. Otherwise stay on coordinates.
// This check runs at dispatch, never in the object-table update loop.
internal static class InteractionApproach
{
    internal static bool Unique(uint baseId, Vector3 point, ulong? expected = null)
    {
        if (baseId == 0 || point.Y < -250f) return false;
        var found = false;
        foreach (var obj in Svc.Objects)
        {
            if (obj == null || obj.BaseId != baseId || !obj.IsTargetable || obj.IsDead || !obj.IsValid()) continue;
            if (found || !Matches(expected, obj.GameObjectId, point, obj.Position)) return false;
            found = true;
        }
        return found;
    }

    internal static bool Matches(ulong? expected, ulong actual, Vector3 target, Vector3 live)
        => (!expected.HasValue || actual == expected.Value)
           && live.Y >= -250f && Vector3.DistanceSquared(target, live) <= 0.25f;
}
