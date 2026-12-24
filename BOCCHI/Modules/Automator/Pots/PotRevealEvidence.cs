using System;
using System.Numerics;

namespace BOCCHI.Modules.Automator.Pots;

internal enum PotPadMatch { Valid, OffPad, OrdinaryCloser }

[Flags]
internal enum PotObjectEvidence
{
    None = 0, OutOfRange = 1, FailedEarlier = 2, OffPad = 4, OrdinaryCloser = 8,
    Targetable = 16, Untargetable = 32, GenericNearby = 64, AlreadyOpened = 128
}

// Only summarize the existing object pass. No object references, timers or additional scans.
internal struct PotRevealEvidence
{
    private DateTimeOffset poolStart;
    private DateTimeOffset last;
    private float nearest;
    internal PotObjectEvidence Seen { get; private set; }
    internal int Passes { get; private set; }
    internal bool Pending { get; private set; }
    internal bool Bonus { get; private set; }
    internal string Nearest => float.IsFinite(nearest) ? nearest.ToString("F1") : "--";

    internal void BeginBonus(DateTimeOffset now)
    {
        if (Bonus) return;
        Bonus = true;
        poolStart = now;
        Pending = false;
    }

    internal void Observe(PotReveal? reveal, uint zone, DateTimeOffset start, DateTimeOffset now)
    {
        if (reveal == null || reveal.At <= last || reveal.Territory != zone || reveal.At < start ||
            reveal.At < poolStart || reveal.At > now || !float.IsFinite(reveal.Origin.LengthSquared())) return;
        last = reveal.At;
        Pending = true;
        Seen = PotObjectEvidence.None;
        nearest = float.PositiveInfinity;
        Passes = 0;
    }

    internal bool BeginPass(DateTimeOffset now)
    {
        if (!Pending || now < last || now - last > TimeSpan.FromSeconds(30)) return false;
        Passes++;
        return true;
    }

    internal void Resolved() => Pending = false;
    internal void Mark(PotObjectEvidence kind) => Seen |= kind;

    internal void Candidate(Vector3 origin, Vector3 position, PotObjectEvidence kind)
    {
        var distance = PotTreasureFilter.Distance2D(origin, position);
        if (distance < nearest) nearest = distance;
        Mark(kind);
    }
}
