using System;

namespace BOCCHI.Modules.Automator.Pots;

// All state belongs to a single coffer hunt. No global navigation or event subscriptions.
internal sealed class PotHuntRecovery
{
    private static readonly TimeSpan BonusLimit = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan FinishGrace = TimeSpan.FromSeconds(30);
    private DateTimeOffset? bonusStart;
    private DateTimeOffset? seenAt;
    private DateTimeOffset? pendingSince;

    internal void BeginBonus(DateTimeOffset now)
    {
        if (bonusStart.HasValue) return;
        bonusStart = now;
        pendingSince = null;
    }

    internal TimeSpan Remaining(DateTimeOffset now, TimeSpan farmLeft)
    {
        if (bonusStart is not { } start) return farmLeft;
        var left = BonusLimit - (now - start);
        return left < farmLeft ? left : farmLeft;
    }

    internal bool BonusExpired(DateTimeOffset now, bool opening)
        => bonusStart is { } start && now - start >= BonusLimit &&
           ((!opening && !Waiting(now)) || now - start >= BonusLimit + FinishGrace);

    // Only a new personal reveal in the current pool can start a wait.
    // The same notification cannot restart it after completion or a pool change.
    internal bool Observe(PotReveal? own, uint zone, DateTimeOffset started, DateTimeOffset now)
    {
        if (own == null || own.Territory != zone || own.At < (bonusStart ?? started) ||
            own.At > now || now - own.At >= FinishGrace || seenAt >= own.At ||
            (bonusStart is { } bonus && own.At - bonus >= BonusLimit) ||
            !float.IsFinite(own.Origin.LengthSquared())) return false;
        seenAt = pendingSince = own.At;
        return true;
    }

    internal bool Waiting(DateTimeOffset now) =>
        pendingSince is { } at && now >= at && now - at < FinishGrace;

    internal bool Unresolved => pendingSince.HasValue;

    internal void Resolved() => pendingSince = null;
}
