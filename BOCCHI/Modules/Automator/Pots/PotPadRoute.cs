using System;
using System.Numerics;

namespace BOCCHI.Modules.Automator.Pots;

internal enum PadResult { Ready, Wait, Skip }

// One active static search point per hunt. Never used for a live chest.
internal sealed class PotPadRoute
{
    private Vector3? pad;
    private Vector3? ground;
    private long nextProbe;
    private int misses;
    private Vector3 origin;
    private long issuedAt;
    private int submissions;
    public void Reset()
    {
        pad = ground = null;
        nextProbe = 0;
        misses = submissions = 0;
    }

    internal static bool SuspectHeight(Vector3 p) =>
        p == new Vector3(-184f, 53.15f, 91f) || p == new Vector3(-172.6f, 53.15f, 103.2f);

    // Ordinary pads need the normal route retry budget even if a local mesh query misses.
    internal static bool RequiresProjection(bool smart, bool live, Vector3 seed) =>
        smart && !live && SuspectHeight(seed);

    internal static bool Near(Vector3 seed, Vector3? hit, float radius, float height) =>
        hit is { } point && Math.Abs(point.Y - seed.Y) <= height &&
        Vector2.DistanceSquared(new(seed.X, seed.Z), new(point.X, point.Z)) <= radius * radius;

    // Never substitute the player's altitude. A different floor at the two
    // historically invalid points needs a local mesh hit AND a matching floor.
    internal static Vector3? Project(Vector3 seed, Func<Vector3,float,float,Vector3?> mesh,
        Func<Vector3,Vector3?> floor)
    {
        var local = mesh(seed, 1.75f, 4f);
        if (Near(seed, local, 1.75f, 4f)) return local;
        var below = floor(seed + Vector3.UnitY * 3);
        if (below is { } hit && Near(seed, hit, 1.75f, SuspectHeight(seed) ? 60f : 4f) &&
            hit.Y <= seed.Y + 3)
        {
            var verified = mesh(hit, 1.75f, 2f);
            if (Near(hit, verified, 1.75f, 1.5f) && Near(seed, verified, 1.75f, SuspectHeight(seed) ? 60f : 4f))
                return verified;
        }
        // Keep the existing short walk-in for pads just outside the mesh.
        var edge = mesh(seed, 4f, 2f);
        return Near(seed, edge, 3.75f, 1.5f) ? edge : null;
    }

    // Probe one nearby spot per scheduled retry. Do not infer a floor from the
    // player's current altitude. Check the mesh and floor in both directions.
    internal static Vector3? LedgeProbe(Vector3 seed, int index, Func<Vector3,float,float,Vector3?> mesh,
        Func<Vector3,Vector3?> floor)
    {
        if (seed != PotPadMemory.Ledge || index is < 0 or > 3) return null;
        var axis = index < 2 ? Vector3.UnitX : Vector3.UnitZ;
        var sample = seed + axis * (index % 2 == 0 ? 1.25f : -1.25f);
        if (floor(sample + Vector3.UnitY * 3) is not { } hit ||
            !Near(sample, hit, 0.65f, 60f) || hit.Y > seed.Y + 3 ||
            mesh(hit, 0.75f, 1.5f) is not { } walk ||
            !Near(hit, walk, 0.75f, 1f) || !Near(seed, walk, 1.65f, 60f) ||
            !Near(walk, floor(walk + Vector3.UnitY), 0.5f, 0.5f)) return null;
        return walk;
    }

    public bool Waiting(Vector3 seed, long now) => pad == seed && now < nextProbe && ground == null;

    public bool Cached(Vector3 seed, out Vector3 target)
    {
        target = seed;
        if (pad != seed || ground is not { } hit) return false;
        target.Y = hit.Y;
        return true;
    }

    public PadResult Resolve(Vector3 seed, long now, Func<Vector3,Vector3?> probe, out Vector3 target,
        Func<int,Vector3?>? nearby = null)
    {
        target = seed;
        if (pad != seed)
        {
            Reset();
            pad = seed;
        }
        if (Cached(seed, out target)) return PadResult.Ready;
        if (now < nextProbe) return PadResult.Wait;
        var hit = nearby != null && misses is > 0 and <= 4 ? nearby(misses - 1) : probe(seed);
        if (hit is not { } point)
        {
            nextProbe = now + (nearby != null ? 200 : 1000);
            return ++misses >= (nearby != null ? 6 : 2) ? PadResult.Skip : PadResult.Wait;
        }
        ground = point;
        target.Y = point.Y;
        return PadResult.Ready;
    }

    public Vector3 Endpoint(Vector3 target) => ground ?? target;

    public static bool WaitForReward(TimeSpan elapsed, bool grace) =>
        elapsed.TotalSeconds < (grace ? 40 : 25);

    public void Sent(Vector3 position, long now)
    {
        if (submissions == 0 || Vector3.DistanceSquared(origin, position) > 2.25f)
        {
            origin = position;
            submissions = 0;
        }
        submissions++;
        issuedAt = now;
    }

    public bool Stalled(Vector3 position, long now)
    {
        if (submissions == 0) return false;
        if (Vector3.DistanceSquared(origin, position) > 2.25f)
        {
            submissions = 0;
            return false;
        }
        return submissions >= 2 && now - issuedAt >= 2000;
    }

    public static bool Arrived(Vector3 position, Vector3 target) =>
        Near(position, target, PotApproach.Reach, 3f);
}
