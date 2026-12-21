using System;
using System.Numerics;

namespace BOCCHI.Modules.Automator.Pots;

// One south bonus hunt only. Bound extra readings and missing-event delays.
internal sealed class BonusCompassCheck
{
    internal enum Action { Wait, Use, Resume }
    private Vector3? previous;
    private DateTimeOffset next, deadline;
    private int samples;
    internal bool Submitted { get; private set; }
    internal bool Pending { get; private set; }

    internal void Begin(DateTimeOffset now, Vector3? origin)
    {
        if (samples != 0) return;
        previous = origin;
        Schedule(now);
    }

    private void Schedule(DateTimeOffset now)
    {
        Pending = true;
        samples++;
        Submitted = false;
        next = now.AddMilliseconds(500);
        deadline = now.AddSeconds(4);
    }

    internal bool Recheck(DateTimeOffset now, Vector3 position)
    {
        if (Pending || samples is 0 or >= 3 || previous is not { } last ||
            PotTreasureFilter.Distance2D(position, last) < 60f) return false;
        previous = position;
        Schedule(now);
        return true;
    }

    internal Action Step(DateTimeOffset now)
    {
        if (!Pending || now >= deadline)
        {
            End();
            return Action.Resume;
        }
        if (Submitted || now < next) return Action.Wait;
        next = now.AddMilliseconds(500);
        return Action.Use;
    }

    internal void Sent(Vector3 position)
    {
        previous = position;
        Submitted = true;
    }

    internal void Received(Vector3 position)
    {
        previous = position;
        End();
    }

    internal void End() => Pending = false;
}
