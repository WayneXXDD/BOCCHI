using BOCCHI.Data;
using System;
using System.Collections.Generic;
using System.Numerics;
using static BOCCHI.Modules.Automator.Pots.PotTreasureFilter;

namespace BOCCHI.Modules.Automator.Pots;

// One final elixir probe per instance. Never share an inferred position with
// other hunts, the static pad list, or generic treasure detection.
internal sealed class PotSouth1977
{
    internal static bool Applies(uint zone, uint fate, bool bonus, bool opened) =>
        zone == ZoneData.SOUTHHORN && fate == 1977 && !bonus && !opened;

    private readonly HashSet<ulong> seenWhileSearching = [];
    private readonly HashSet<ulong> existing = [];
    private readonly Vector3 probe;
    private DateTimeOffset? sent;
    private DateTimeOffset? firstSeen;
    private ulong observed;
    private bool ambiguous;
    internal bool Reported { get; set; }
    private ulong? Locked { get; set; }
    internal PotSouth1977(Vector3 probe) => this.probe = probe;

    internal void Before(ulong id) => seenWhileSearching.Add(id);

    // A successful item request can still need another attempt. Freeze the
    // pre-use snapshot at the last request, not when the chat line arrives.
    internal void Sent(DateTimeOffset now)
    {
        sent = now;
        existing.UnionWith(seenWhileSearching);
    }

    internal bool Holds(ulong id, ulong? current) => Locked == id && current == id;

    internal bool CanInspect(PotReveal? own, DateTimeOffset now) =>
        Locked == null && !ambiguous && sent is { } at && own != null &&
        own.Territory == ZoneData.SOUTHHORN && own.At >= at && (own.At - at).TotalSeconds <= 4 &&
        now >= own.At && (now - own.At).TotalSeconds <= 5 &&
        Distance2D(probe, own.Origin) <= 3 && MathF.Abs(probe.Y - own.Origin.Y) <= 4;

    // Remember ambiguity even when a second object disappears between frames.
    internal bool Observe(ulong id, DateTimeOffset now)
    {
        if (id == 0 || existing.Contains(id) || observed != 0 && observed != id)
            ambiguous = true;
        if (ambiguous) return false;
        observed = id;
        firstSeen ??= now;
        return true;
    }

    internal void Missing() => firstSeen = null;

    internal bool TryLock(PotReveal own, DateTimeOffset now, PotCompass compass, ulong id, Vector3 point,
        uint owner, uint player, IReadOnlyList<Vector3> pads, IReadOnlyList<Vector3> ordinary)
    {
        if (!CanInspect(own, now) || id == 0 || observed != id ||
            ordinary.Count == 0 || firstSeen is not { } first || (now - first).TotalMilliseconds < 350 || (owner is not (0 or 0xE0000000) && owner != player) ||
            Distance2D(own.Origin, point) > 10 || MathF.Abs(own.Origin.Y - point.Y) > 4 ||
            !compass.ConfirmsProbe(point))
            return false;

        // ClassifyPad returns OffPad before checking ordinary treasure.
        // Keep the ordinary-coffer veto even outside the static pad radius.
        float nearest = float.PositiveInfinity;
        for (int i = 0; i < pads.Count; i++)
            nearest = MathF.Min(nearest, Distance2D(point, pads[i]));
        if (nearest <= RevealSpotTolerance || !float.IsFinite(nearest)) return false;
        for (int i = 0; i < ordinary.Count; i++)
            if (Distance2D(point, ordinary[i]) <= nearest) return false;

        Locked = id;
        return true;
    }
}
