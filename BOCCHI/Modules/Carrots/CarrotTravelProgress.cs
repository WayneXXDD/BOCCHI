using System;
using System.Numerics;

namespace BOCCHI.Modules.Carrots;

public sealed class CarrotTravelProgress
{
    private Vector2? anchor;
    public void Reset() => anchor = null;

    // A valid path around a wall can move away from the goal for many seconds.
    // Horizontal displacement is progress; jumping in place or camera jitter is not.
    public bool Observe(Vector3 position, bool moving)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Z)) return false;
        var current = new Vector2(position.X, position.Z);
        if (!moving || anchor == null) { anchor = current; return false; }
        if (Vector2.DistanceSquared(anchor.Value, current) < 4f) return false;
        anchor = current;
        return true;
    }

    public static bool DelayRemount(long? combatEndedAt, long now, float distance) =>
        combatEndedAt.HasValue && now >= combatEndedAt.Value && now - combatEndedAt.Value < 5000
        && float.IsFinite(distance) && distance <= 60f;
}
