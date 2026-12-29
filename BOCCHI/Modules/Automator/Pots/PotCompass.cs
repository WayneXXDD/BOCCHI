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
    private Dictionary<Vector3, Vector3>? blocked;
    private Vector3? retried;
    private bool closeProbeTried;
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

    // Keep only static pads skipped for a route failure. Missing meshes, empty
    // chests and repeated probes must not re-enter the candidate queue.
    internal void RememberBlocked(Vector3 pad, Vector3 from)
    {
        if (!retried.HasValue) (blocked ??= new())[pad] = from;
    }

    private int Matches(Vector3 point)
    {
        int count = 0;
        foreach (var h in history)
            if (AngleDelta(Bearing(h.From, point), h.Bearing) <= OctantTolerance + 3f &&
                FitsDistance(Distance2D(h.From, point), h.Range))
                count++;
        return count;
    }

    // Input is already sorted nearest-first and excludes skipped/visited pads.
    // Preserve that order for ties and for pads without corroboration.
    internal List<Vector3> PrioritizeFallback(List<Vector3> pads) =>
        history.Count < 2 ? pads : pads.OrderByDescending(p => Math.Max(0, Matches(p) - 1)).ToList();

    private Vector3? Probe(Vector3 from, float angle, float length, Func<Vector3, Vector3?> project)
    {
        var radians = angle * MathF.PI / 180f;
        var seed = from + new Vector3(MathF.Sin(radians), 0, -MathF.Cos(radians)) * length;
        if (project(seed) is not { } point || !float.IsFinite(point.LengthSquared())
            || Distance2D(point, seed) > 2f || MathF.Abs(point.Y - from.Y) > 4f
            || Visited(point) || Distance2D(from, point) <= PotApproach.Reach)
            return null;
        LocalProbe = true;
        return point;
    }

    // The local projection is only a search hint. Never insert it into the static pad table.
    internal bool HasCloseProbe => LocalProbe && history.Count >= 2 &&
        history[^2].Range == PotHintDistance.Close && history[^1].Range == PotHintDistance.Immediate &&
        Distance2D(history[^2].From, history[^1].From) >= 8f;

    internal bool ConfirmsProbe(Vector3 point)
    {
        if (!HasCloseProbe || !float.IsFinite(point.LengthSquared())) return false;
        for (int i = history.Count - 2; i < history.Count; i++)
        {
            var h = history[i];
            if (!FitsDistance(Distance2D(h.From, point), h.Range) ||
                AngleDelta(Bearing(h.From, point), h.Bearing) > OctantTolerance)
                return false;
        }
        return true;
    }

    private List<Vector3> Recover(List<Vector3> ranked, List<Vector3> fresh, PotHintDirection direction,
        TimeSpan remaining, Func<Vector3, Vector3?> project, bool southPrimary)
    {
        var (from, angle, range) = history[^1];
        bool Fits(Vector3 p) => FitsDistance(Distance2D(from, p), range);
        if (ranked.Any(p => Fits(p) && Matches(p) >= 2)) return ranked;

        Recovered = true;
        var alternatives = Narrow(fresh.Where(Fits), from, direction, range, OctantTolerance);
        if (alternatives.Any(p => Matches(p) >= 2)) return alternatives;

        // One new approach per chest, from a materially different position,
        // only if the most recent reading and a majority support the pad.
        if (!retried.HasValue && blocked is { } failed && remaining.TotalSeconds > 45)
        {
            var retries = Narrow(failed.Keys.Where(p => !Visited(p) && Fits(p) &&
                Distance2D(from, failed[p]) >= 60 && Matches(p) * 2 > history.Count),
                from, direction, range, OctantTolerance);
            if (retries.Count > 0)
            {
                retried = retries.OrderByDescending(Matches).First();
                return [retried.Value];
            }
        }

        // South 1977: a Far hint from a new slope can be much stronger evidence
        // than the earlier BeyondFar retry. Never substitute a cross-island route
        // when a different blocked pad matches every reading from this hunt.
        if (southPrimary && range == PotHintDistance.Far && history.Count >= 3 &&
            retried is { } previous && blocked is { } routes && remaining.TotalSeconds > 45 &&
            alternatives.Count == 0 && !ranked.Any(Fits) && Distance2D(from, history[^2].From) >= 60)
        {
            var localRetries = Narrow(routes.Keys.Where(p => p != previous && !Visited(p) && Fits(p) &&
                Distance2D(from, routes[p]) >= 60 && Matches(p) == history.Count),
                from, direction, range, OctantTolerance);
            if (localRetries.Count != 0)
            {
                blocked = null; // at most one extra approach per primary coffer
                return [localRetries[0]];
            }
        }

        if (alternatives.Count > 0) return alternatives;
        if (range != PotHintDistance.Close) return ranked;
        var nearby = Narrow(fresh.Where(Fits), from, direction, range, WideTolerance);
        if (nearby.Count > 0) return nearby;
        if (!closeProbeTried && remaining.TotalSeconds > 30)
        {
            closeProbeTried = true;
            if (Probe(from, angle, 20, project) is { } point) return [point];
        }
        return ranked;
    }

    public List<Vector3> Select(List<Vector3> available, IEnumerable<Vector3> candidates, Vector3 from,
        PotHintDirection direction, PotHintDistance range, bool confirmed, TimeSpan remaining,
        Func<Vector3, Vector3?> project)
        => Select(available, candidates, from, direction, range, confirmed, remaining, project, false);

    internal List<Vector3> Select(List<Vector3> available, IEnumerable<Vector3> candidates, Vector3 from,
        PotHintDirection direction, PotHintDistance range, bool confirmed, TimeSpan remaining,
        Func<Vector3, Vector3?> project, bool recoverConflicts, bool southPrimary = false)
    {
        LocalProbe = false;
        Recovered = false;
        var bearing = HintBearing(direction);
        var newReading = confirmed && !Visited(from);
        if (newReading && bearing.HasValue)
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
                foreach (float length in new float[] { 6f, 12f, 17f })
                {
                    if (Probe(from, angle, length, project) is not { } point) continue;
                    probes++;
                    return [point];
                }
            }
            if (ranked.Count == 0)
                return fresh.Where(p => Distance2D(from, p) <= 22f).OrderBy(p => Distance2D(from, p)).ToList();
        }

        // A bearing alone can send us hundreds of yalms away after a Close
        // reading. Re-open the filtered pool only if independent hints disagree.
        if (recoverConflicts && newReading && history.Count >= 2 && bearing.HasValue &&
            range is PotHintDistance.Close or PotHintDistance.Far or PotHintDistance.BeyondFar)
            ranked = Recover(ranked, fresh, direction, remaining, project, southPrimary);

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
