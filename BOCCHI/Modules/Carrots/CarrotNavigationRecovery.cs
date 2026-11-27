using System;
using Ocelot.IPC;

namespace BOCCHI.Modules.Carrots;

// Legacy Ocelot Stop maps only to Path.Stop. SimpleMove can still publish an
// already completed query on its next Update; hold movement until it is drained.
public sealed class CarrotNavigationRecovery(Action<Action> nextTick, Action<Exception> reportFailure)
{
    private VNavmesh? draining;
    private bool restoreMovementAllowed;

    public bool IsDraining => draining != null;

    public void Stop(VNavmesh navigation)
    {
        navigation.Stop();
        if (draining != null) return;
        if (!navigation.IsSimpleMoveInProgress() && !navigation.IsPathfinding()) return;

        restoreMovementAllowed = navigation.IsMovementAllowed();
        draining = navigation;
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
        if (failure != null) reportFailure(failure);
    }
}
