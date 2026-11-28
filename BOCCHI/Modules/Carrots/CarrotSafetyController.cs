using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace BOCCHI.Modules.Carrots;

public enum CarrotSafetyPhase { Idle, Retreating, Settling, Dead, Reviving }

public readonly record struct CarrotSafetySettings(bool Flee, bool AutoReturn, int ReturnDelaySeconds, bool ResumeAfterDeath);
public readonly record struct CarrotSafetyFrame(bool Running, bool Paused, bool Dead, bool Loading,
    bool InCombat, bool Mounted, Vector3 Position, IReadOnlyList<Vector3> Attackers, Vector3 Camp, bool ReadyForRevival = true);

public interface ICarrotSafetyHost
{
    void PauseSearch();
    void ResumeSearch(Vector3? danger);
    void SuspendForDeath();
    void StopMovement();
    bool NavigationBusy { get; }
    bool NavigationReady { get; }
    void MoveTo(Vector3 destination);
    Vector3? FindEscapeExtension(Vector3 position, IReadOnlyList<Vector3> attackers, Vector3 lastDanger, IReadOnlyList<Vector3> blocked);
    void SuppressCombat();
    void Sprint();
    bool RequestDeathReturn();
    void Log(string message);
}

// Owns only the North Horn carrot pause. Manual pauses/stops always win.
// All time/state decisions are shared by production and off-game regression tests.
public sealed class CarrotSafetyController(ICarrotSafetyHost host, Func<long>? clock = null)
{
    private readonly Func<long> now = clock ?? (() => Environment.TickCount64);
    private readonly List<Vector3> trail = [];
    private readonly Queue<Vector3> retreat = [];
    private readonly List<Vector3> blocked = [];
    private Vector3? target, progressPosition, lastPosition;
    private Vector3? danger;
    private long lastProgress, nextPath, nextCombat, nextSprint, retryReturn;
    private long? deadSince, settledSince;
    private bool ownsPause, wasDead, manualDeathPause;
    private int blockedAttempts;
    public CarrotSafetyPhase Phase { get; private set; }
    public bool Holding => ownsPause || wasDead;
    public long ReturnConfirmationUntil { get; private set; }

    public bool Update(CarrotSafetyFrame f, CarrotSafetySettings settings)
    {
        long time = now();
        if (!f.Running) { Reset(); return false; }
        if (f.Dead)
        {
            if (!wasDead)
            {
                wasDead = true;
                manualDeathPause = f.Paused && !ownsPause;
                deadSince = time;
                settledSince = null;
                retreat.Clear(); target = null; trail.Clear();
                // The core must retain wasDown but not an escape-owned pause.
                if (ownsPause) { host.ResumeSearch(null); ownsPause = false; }
                host.SuspendForDeath();
                host.SuppressCombat();
                host.Log("Carrot hunt: dead; preserving unfinished pads for recovery.");
            }
            Phase = CarrotSafetyPhase.Dead;
            if (!settings.AutoReturn || manualDeathPause)
                ReturnConfirmationUntil = 0;
            else if (!f.Loading && time - deadSince!.Value >= Math.Clamp(settings.ReturnDelaySeconds, 1, 60) * 1000L
                && time >= retryReturn)
            {
                retryReturn = time + 10_000;
                // Host refuses to issue a request while an unrelated dialog is open.
                ReturnConfirmationUntil = host.RequestDeathReturn() ? time + 10_000 : 0;
            }
            return true;
        }
        if (f.Loading)
        {
            trail.Clear(); lastPosition = null;
            settledSince = null;
            if (ownsPause) { host.StopMovement(); target = null; retreat.Clear(); }
            ReturnConfirmationUntil = 0;
            return true;
        }
        if (wasDead)
        {
            Phase = CarrotSafetyPhase.Reviving;
            ReturnConfirmationUntil = 0;
            if (!f.ReadyForRevival) { settledSince = null; return true; }
            if (f.InCombat)
            {
                settledSince = null;
                if (settings.Flee && settings.ResumeAfterDeath && !manualDeathPause)
                {
                    wasDead = false; deadSince = null; retryReturn = 0;
                    host.ResumeSearch(null);
                    return Update(f with { Paused = false }, settings);
                }
                return true;
            }
            settledSince ??= time;
            if (time - settledSince < 3000) return true;
            wasDead = false; deadSince = null; settledSince = null; retryReturn = 0;
            if (manualDeathPause || !settings.ResumeAfterDeath)
            {
                host.PauseSearch();
                manualDeathPause = false;
                Phase = CarrotSafetyPhase.Idle;
                return true;
            }
            host.ResumeSearch(danger);
            trail.Clear(); lastPosition = null;
            Phase = CarrotSafetyPhase.Idle;
            host.Log("Carrot hunt: revived and ready; replanning unfinished pads.");
            return true;
        }
        if (f.Paused && !ownsPause) return false;

        if (ownsPause)
        {
            // A pause made through the UI relinquishes this controller first.
            if (!f.Paused) { Reset(); return false; }
            if (!settings.Flee)
            {
                host.StopMovement(); ownsPause = false;
                host.ResumeSearch(danger);
                Phase = CarrotSafetyPhase.Idle;
                return true;
            }
            if (!f.InCombat)
            {
                Phase = CarrotSafetyPhase.Settling;
                if (settledSince == null) { host.StopMovement(); settledSince = time; }
                if (time - settledSince < 3000) return true;
                host.StopMovement(); ownsPause = false;
                host.ResumeSearch(danger);
                trail.Clear(); lastPosition = null;
                settledSince = null; target = null; retreat.Clear();
                Phase = CarrotSafetyPhase.Idle;
                host.Log("Carrot hunt: out of combat for 3 seconds; continuing away from the recent danger.");
                return true;
            }
            settledSince = null;
            Phase = CarrotSafetyPhase.Retreating;
            TickRetreat(f, time);
            return true;
        }
        if (f.InCombat && settings.Flee)
        {
            ownsPause = true;
            danger = f.Attackers.Count > 0 ? f.Attackers.OrderBy(p => FlatDistance(p, f.Position)).First() : f.Position;
            host.PauseSearch();
            BuildRetreat(f);
            Phase = CarrotSafetyPhase.Retreating;
            nextCombat = nextSprint = nextPath = 0; target = null; blockedAttempts = 0;
            host.Log("Carrot hunt: attacked; retreating without fighting.");
            TickRetreat(f, time);
            return true;
        }
        RecordTrail(f.Position);
        return false;
    }

    private void RecordTrail(Vector3 position)
    {
        if (!Finite(position)) return;
        if (lastPosition is { } last && Vector3.Distance(last, position) > 80f) trail.Clear();
        lastPosition = position;
        if (trail.Count == 0 || Vector3.Distance(trail[^1], position) >= 6f)
        {
            trail.Add(position);
            if (trail.Count > 100) trail.RemoveAt(0);
        }
    }

    private void BuildRetreat(CarrotSafetyFrame f)
    {
        retreat.Clear();
        var previous = trail.Where(p => Vector3.Distance(f.Position,p) > 5f).Select(p => (Vector3?)p).LastOrDefault();
        if (f.Attackers.Count > 0 && previous is { } prior
            && Vector3.Dot(prior-f.Position, f.Position-(danger ?? f.Position)) < 0
            && host.FindEscapeExtension(f.Position, f.Attackers, danger ?? f.Position, blocked) is { } away)
        {
            retreat.Enqueue(away);
            return;
        }
        // Reverse actual travelled positions, preserving corners and floor changes.
        // Never project a straight line through an unknown wall.
        for (int i = trail.Count - 1; i >= 0; --i)
            if (Vector3.Distance(f.Position, trail[i]) > 5f)
                retreat.Enqueue(trail[i]);
        // Navmesh supplies the actual route to camp if the recorded trail runs out.
        if (Finite(f.Camp) && Vector3.Distance(f.Position, f.Camp) > 8f)
            retreat.Enqueue(f.Camp);
    }

    private void TickRetreat(CarrotSafetyFrame f, long time)
    {
        if (time >= nextCombat) { nextCombat = time + 1000; host.SuppressCombat(); }
        if (!f.Mounted && time >= nextSprint) { nextSprint = time + 3000; host.Sprint(); }
        if (!host.NavigationReady) return;
        if (target is { } destination && Vector3.Distance(f.Position, destination) <= 3f)
        {
            host.StopMovement(); target = null; blockedAttempts = 0;
        }
        if (target == null)
        {
            while (retreat.Count > 0 && Vector3.Distance(f.Position, retreat.Peek()) <= 3f)
                retreat.Dequeue();
            if (retreat.Count == 0)
            {
                if (time < nextPath) return;
                nextPath = time + 2000;
                // Still chased: extend onto a navmesh point away from current attackers.
                if (host.FindEscapeExtension(f.Position, f.Attackers, danger ?? f.Position, blocked) is { } extension
                    && Vector3.Distance(f.Position, extension) > 10f)
                    retreat.Enqueue(extension);
                else return;
            }
            target = retreat.Dequeue();
            progressPosition = f.Position; lastProgress = time; nextPath = time;
        }
        if (progressPosition is not { } progress || FlatDistance(progress, f.Position) >= 0.75f)
        {
            progressPosition = f.Position; lastProgress = time;
        }
        if (time - lastProgress >= 6000)
        {
            host.StopMovement();
            lastProgress = time; nextPath = time + 500;
            if (++blockedAttempts >= 2)
            {
                blocked.Add(target!.Value);
                if (blocked.Count > 12) blocked.RemoveAt(0);
                target = null; blockedAttempts = 0;
                host.Log("Carrot hunt: retreat waypoint blocked; trying the next recorded point/camp route.");
            }
            return;
        }
        if (time >= nextPath && !host.NavigationBusy)
        {
            nextPath = time + 2000;
            host.MoveTo(target.Value);
        }
    }

    public bool CanConfirmReturn(bool dead) =>
        dead && wasDead && ReturnConfirmationUntil > 0 && now() <= ReturnConfirmationUntil;
    public void ConfirmedReturn() => ReturnConfirmationUntil = 0;

    // The UI calls this before setting its manual pause, preventing auto-resume.
    public void Cancel()
    {
        if (ownsPause || wasDead) host.StopMovement();
        Reset();
    }
    private void Reset()
    {
        ownsPause = wasDead = manualDeathPause = false;
        deadSince = settledSince = null;
        target = progressPosition = lastPosition = danger = null;
        trail.Clear(); retreat.Clear(); blocked.Clear();
        retryReturn = ReturnConfirmationUntil = 0;
        Phase = CarrotSafetyPhase.Idle;
    }
    private static bool Finite(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
    private static float FlatDistance(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
}
