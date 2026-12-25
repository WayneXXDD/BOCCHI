using System;
using Ocelot.IPC;

namespace BOCCHI.Modules.Carrots;

// Legacy Ocelot Stop maps only to Path.Stop. SimpleMove can still publish an
// already completed query on its next Update; hold movement until it is drained.
public sealed class CarrotNavigationRecovery(Action<Action> nextTick, Action<Exception> reportFailure, Func<long>? nowMilliseconds = null)
{
    public const long MaxDrainMilliseconds = 3000;
    private readonly Func<long> clock = nowMilliseconds ?? (() => Environment.TickCount64);
    private long deadline;
    private VNavmesh? draining;
    private bool restoreMovementAllowed;

    public bool IsDraining => draining != null;
    public bool HasFailed { get; private set; }

    public void ResetFailure() => HasFailed = false;

    public void Stop(NavigationClient navigation)
    {
        // Only the legacy engine needs a global movement lock while draining.
        if (navigation.Legacy is { } legacy) Stop(legacy);
        else navigation.Stop();
    }

    public void Stop(VNavmesh navigation)
    {
        navigation.Stop();
        if (HasFailed || draining != null) return;
        if (!navigation.IsSimpleMoveInProgress() && !navigation.IsPathfinding()) return;

        restoreMovementAllowed = navigation.IsMovementAllowed();
        draining = navigation;
        deadline = clock() + MaxDrainMilliseconds;
        try
        {
            navigation.SetMovementAllowed(false);
            navigation.CancelAllPathfinds();
            nextTick(Drain);
        }
        catch (Exception exception)
        {
            Finish(exception);
        }
    }

    private void Drain()
    {
        var navigation = draining;
        if (navigation == null) return;
        try
        {
            navigation.Stop();
            if (navigation.IsSimpleMoveInProgress() || navigation.IsPathfinding())
            {
                if (clock() >= deadline)
                {
                    Finish(new TimeoutException("vnavmesh did not finish cancelling the carrot route within three seconds."));
                    return;
                }
                nextTick(Drain);
                return;
            }
            Finish();
        }
        catch (Exception exception)
        {
            Finish(exception);
        }
    }

    private void Finish(Exception? failure = null)
    {
        var navigation = draining;
        if (navigation == null) return;
        draining = null;
        try
        {
            navigation.Stop();
        }
        catch (Exception exception)
        {
            failure ??= exception;
        }
        finally
        {
            // Preserve the user's original movement permission, including false.
            try { navigation.SetMovementAllowed(restoreMovementAllowed); }
            catch (Exception exception) { failure ??= exception; }
        }
        if (failure != null)
        {
            HasFailed = true;
            reportFailure(failure);
        }
    }
}
