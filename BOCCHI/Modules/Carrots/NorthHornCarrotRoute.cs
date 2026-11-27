// Adapted from OhKannaDuh/BOCCHI 4.3.0.0, AGPL-3.0-or-later:
// NorthHornCarrotRegions, NorthHorn/carrot_locations.json and CarrotHunterService.
using BOCCHI.Pathfinding;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace BOCCHI.Modules.Carrots;

public static class NorthHornCarrotRoute
{
    private static readonly (int Id, Vector3 Position)[] Authored =
    [
        (1, new Vector3(-258.7481f, 3.588304f, 53.59217f)),
        (2, new Vector3(-254f, 54.388798f, -739f)),
        (3, new Vector3(-580.706f, 160.923f, 794.941f)),
        (4, new Vector3(287.2872f, 142.99992f, -366.9024f)),
        (5, new Vector3(756.858f, 68.92707f, -79.33746f)),
        (6, new Vector3(-847.9f, 114f, 196.6f)),
        (7, new Vector3(-560.9f, 50.74249f, -447f)),
        (8, new Vector3(625.8f, 61.06923f, -846.3f)),
        (9, new Vector3(7.60699f, 4.3169565f, -35.67316f)),
        (10, new Vector3(-608.8f, 59.286507f, 373.9f)),
        (11, new Vector3(-857.4f, 71.45287f, 379.6f)),
        (12, new Vector3(226f, 90.400055f, 904f)),
        (13, new Vector3(-814.6948f, 5.6813054f, -561.0853f)),
        (14, new Vector3(-500f, 48.000004f, -867.6f)),
        (15, new Vector3(108f, 22.332209f, -556f)),
        (16, new Vector3(-808f, 6.3495464f, -879f)),
        (17, new Vector3(960f, 97.05797f, -879f)),
        (18, new Vector3(-124f, 76.75548f, 777f)),
        (19, new Vector3(-35f, 72.89336f, -860f)),
        (20, new Vector3(-604f, 160.05638f, 939.1f)),
        (21, new Vector3(882.1526f, 53.999996f, 115.9092f)),
        (22, new Vector3(923f, 80.26997f, -277f)),
        (23, new Vector3(-129.7795f, 8.029996f, -171.18f)),
        (24, new Vector3(853.9f, 70.20017f, -343.3f)),
        (25, new Vector3(-956.1f, 157.8f, 720.2f)),
    ];

    public static IReadOnlyDictionary<uint, Vector3> BakedPositions { get; } =
        Authored.ToDictionary(p => RuntimeNodeId.FromPosition(p.Position), p => p.Position);

    public static int Region(Vector3 p) => p.Z < -300f ? p.X < -200f ? 2 : 3 :
        p.X < -400f ? 1 : p.X > 500f && p.Z < -200f ? 3 : 0;

    public static uint NodeId(Vector3 position)
    {
        var nearest = BakedPositions.OrderBy(p => Vector3.DistanceSquared(p.Value, position)).First();
        return Vector3.DistanceSquared(nearest.Value, position) <= 25f
            ? nearest.Key : RuntimeNodeId.FromPosition(position);
    }

    public static Dictionary<uint, Vector3> Merge(IEnumerable<KeyValuePair<uint, Vector3>> observed)
    {
        var result = BakedPositions.ToDictionary();
        foreach (var pair in observed)
        {
            if (!float.IsFinite(pair.Value.X) || !float.IsFinite(pair.Value.Y) || !float.IsFinite(pair.Value.Z)) continue;
            var id = NodeId(pair.Value);
            if (!result.ContainsKey(id)) result[id] = pair.Value;
        }
        return result;
    }

    public static List<uint> Order(Vector3 start, IEnumerable<uint> requested, IReadOnlyDictionary<uint, Vector3> positions)
    {
        var remaining = requested.Distinct().Where(positions.ContainsKey).ToHashSet();
        var result = new List<uint>();
        for (int region = 0; region < 4; region++)
        {
            var inRegion = remaining.Where(id => Region(positions[id]) == region).ToHashSet();
            while (inRegion.Count > 0)
            {
                var next = inRegion.OrderBy(id => Vector3.DistanceSquared(start, positions[id])).ThenBy(id => id).First();
                result.Add(next);
                start = positions[next];
                inRegion.Remove(next);
            }
        }
        return result;
    }

    // North Horn main map 1135 (o6b2/01): SizeFactor=100 and zero offsets.
    // Dalamud MapUtil: map = 0.02 * world + 21.48.
    // The user-confirmed opening at map (3.5, 34.9) is world (-899, 671).
    // Keep the original wind landing, then require the wall opening before pad 25.
    private static readonly Vector3[] WestWallApproach =
    [
        new(-904f, 157.8f, 636f),
        new(-899f, 157.8f, 671f),
    ];

    public static bool TryApproachVia(uint nodeId, out Vector3 via) => TryApproachVia(nodeId, 0, out via);

    public static bool TryApproachVia(uint nodeId, int index, out Vector3 via) =>
        TryApproachVia(nodeId, BakedPositions.GetValueOrDefault(nodeId), index, out via);

    public static bool UsesWestWallOpening(uint nodeId, Vector3 position) =>
        nodeId == RuntimeNodeId.FromPosition(Authored.Single(p => p.Id == 25).Position)
        || (MathF.Abs(position.Y - 157.8f) <= 4f
            && Vector2.DistanceSquared(new(position.X, position.Z), new(-954f, 706f)) <= 20f * 20f);

    public static bool TryApproachVia(uint nodeId, Vector3 expectedPosition, int index, out Vector3 via)
    {
        if (UsesWestWallOpening(nodeId, expectedPosition)
            && index >= 0 && index < WestWallApproach.Length)
        {
            via = WestWallApproach[index];
            return true;
        }
        via = default;
        return false;
    }

    public static int InitialApproachIndex(uint nodeId, Vector3 player) =>
        InitialApproachIndex(nodeId, BakedPositions.GetValueOrDefault(nodeId), player);

    public static int InitialApproachIndex(uint nodeId, Vector3 expectedPosition, Vector3 player)
    {
        if (!TryApproachVia(nodeId, expectedPosition, 1, out var opening)) return 0;
        // Close to the carrot, on its floor and clearly west of the reported
        // wall stall, the player is already inside. Do not leave and re-enter
        // for a nearby runtime pad or after a fight inside the enclosure.
        if (player.X <= -935f && MathF.Abs(player.Y - expectedPosition.Y) <= 4f
            && Vector3.DistanceSquared(player, expectedPosition) <= 20f * 20f)
            return WestWallApproach.Length;
        var landing = WestWallApproach[0];
        // Already on the ridge, including the reported wall stall: go to the
        // opening instead of walking back to the wind landing after a resume.
        return MathF.Abs(player.Y - opening.Y) <= 4f
            && Vector3.DistanceSquared(player, opening) <= Vector3.DistanceSquared(player, landing) ? 1 : 0;
    }

    public static bool HasReachedApproach(Vector3 player, Vector3 waypoint, int index) =>
        Vector2.Distance(new(player.X, player.Z), new(waypoint.X, waypoint.Z)) <= (index == 0 ? 3f : 1.5f)
        && MathF.Abs(player.Y - waypoint.Y) <= 4f;

    public static Vector3 LateralNudge(Vector3 from, Vector3 to)
    {
        var d = new Vector2(to.X - from.X, to.Z - from.Z);
        if (d.LengthSquared() < 0.01f) d = Vector2.UnitX;
        d = Vector2.Normalize(d);
        return from + new Vector3(-d.Y * 3f, 0, d.X * 3f);
    }
}
