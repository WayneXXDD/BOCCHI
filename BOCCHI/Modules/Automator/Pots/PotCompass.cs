using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static BOCCHI.Modules.Automator.Pots.PotTreasureFilter;

namespace BOCCHI.Modules.Automator.Pots;

// One compass per chest. Only a confirmed elixir hint counts as a search.
public sealed class PotCompass
{
    private readonly record struct Reading(Vector3 From, float Bearing, PotHintDistance Range);
    private readonly List<Reading> history = new(10);
    private readonly List<Vector3> searched = new(10);
    private int probes;

    public bool Recovered { get; private set; }
    public bool LocalProbe { get; private set; }

    public bool Visited(Vector3 point)
    {
        foreach (var previous in searched)
            if (Distance2D(previous, point) <= PotApproach.Reach && MathF.Abs(point.Y - previous.Y) <= 4f)
                return true;
        return false;
    }

    internal static bool FitsDistance(float d, PotHintDistance range) => range switch
    {
        PotHintDistance.Immediate => d <= 22,
        PotHintDistance.Close => d >= 18 && d <= 105,
        PotHintDistance.Far => d >= 95 && d <= 205,
        PotHintDistance.BeyondFar => d >= 195,
        _ => true,
    };

    // Distance bands are estimates. Keep inconsistent readings as soft evidence.
    private int Support(Vector3 point)
    {
        int support = 0;
        foreach (var h in history)
        {
            float error = AngleDelta(Bearing(h.From, point), h.Bearing);
            if (error <= OctantTolerance + 3f) support += 2;
            if (FitsDistance(Distance2D(h.From, point), h.Range)) support++;
        }
        return support;
    }

    public List<Vector3> Select(List<Vector3> available, IEnumerable<Vector3> candidates, Vector3 from,
        PotHintDirection direction, PotHintDistance range, bool confirmed, TimeSpan remaining,
        Func<Vector3, Vector3?> project)
    {
        LocalProbe = false;
        Recovered = false;
        var bearing = HintBearing(direction);
        if (confirmed && bearing.HasValue && !Visited(from))
        {
            searched.Add(from);
            history.Add(new Reading(from, bearing.Value, range));
        }

        var allowed = available.ToHashSet();
        var basis = candidates.Where(allowed.Contains).ToList();
        if (basis.Count == 0) basis = available;
        var ranked = Narrow(basis, from, direction, range, OctantTolerance);
        Recovered = ranked.Count == 0 || Visited(ranked[0]);
        ranked.RemoveAll(Visited);
        var fresh = available.Where(p => !Visited(p)).ToList();
        if (Recovered || ranked.Count == 0 || range == PotHintDistance.Immediate)
            ranked = Narrow(fresh, from, direction, range, OctantTolerance);

        if (range == PotHintDistance.Immediate && bearing is { } angle)
        {
            ranked.RemoveAll(p => !FitsDistance(Distance2D(from, p), range));
            if (ranked.Count == 0)
                ranked = Narrow(fresh.Where(p => FitsDistance(Distance2D(from, p), range)),
                    from, direction, range, WideTolerance);
            if (ranked.Count == 0 && confirmed && probes < 3)
            {
                // A recorded pad may be a few yalms off. Only probe on the local mesh.
                var radians = angle * MathF.PI / 180f;
                var step = new Vector3(MathF.Sin(radians), 0, -MathF.Cos(radians));
                foreach (float length in new float[] { 6f, 12f, 17f })
                {
                    var seed = from + step * length;
                    if (project(seed) is not { } point || !float.IsFinite(point.LengthSquared())
                        || Distance2D(point, seed) > 2f || MathF.Abs(point.Y - from.Y) > 4f
                        || Visited(point) || Distance2D(from, point) <= PotApproach.Reach)
                        continue;
                    probes++;
                    LocalProbe = true;
                    return [point];
                }
            }
            if (ranked.Count == 0)
                return fresh.Where(p => Distance2D(from, p) <= 22f).OrderBy(p => Distance2D(from, p)).ToList();
        }

        if (ranked.Count == 0)
            ranked = Narrow(fresh, from, direction, range, WideTolerance);
        if (ranked.Count == 0)
            ranked = fresh;

        if (history.Count < 2 && remaining > TimeSpan.FromSeconds(90))
            return ranked;
        var order = ranked.OrderByDescending(p => FitsDistance(Distance2D(from, p), range));
        if (remaining <= TimeSpan.FromSeconds(90))
            return order.ThenBy(p => Distance2D(from, p)).ToList();
        return order.ThenByDescending(Support)
            .ThenBy(p => MathF.Abs(Distance2D(from, p) - ExpectedDistance(range))).ToList();
    }
}
