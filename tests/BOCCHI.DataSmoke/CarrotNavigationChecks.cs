using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using BOCCHI.Modules.Carrots;
using Ocelot.IPC;

public static class CarrotNavigationChecks
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var ticks = new Queue<Action>();
        var errors = new List<Exception>();
        var nav = new PendingNavigation { Pending = true, Running = true, Allowed = true };
        var recovery = new CarrotNavigationRecovery(ticks.Enqueue,errors.Add);
        recovery.Stop(nav.Adapter);
        Check(recovery.IsDraining && !nav.Allowed && !nav.Running && nav.CancelCount == 1 && ticks.Count == 1,
            "Stopping an unfinished SimpleMove must cancel it and gate movement until its result is drained.");
        recovery.Stop(nav.Adapter);
        Check(nav.CancelCount == 1 && ticks.Count == 1, "Repeated cleanup must not reload the mesh or schedule duplicate drain loops.");
        ticks.Dequeue()();
        Check(recovery.IsDraining && !nav.Allowed && ticks.Count == 1,
            "A still-pending old query must keep movement blocked across framework ticks.");

        // AsyncMoveRequest.Update can publish a result computed before cancellation.
        nav.Pending = false;
        nav.Running = true;
        Check(!nav.CanMove, "An old query finishing after Stop must not regain movement permission.");
        ticks.Dequeue()();
        Check(!recovery.IsDraining && nav.Allowed && !nav.Running && ticks.Count == 0 && errors.Count == 0,
            "Drain must clear a late old path before restoring movement for the next carrot.");

        nav = new PendingNavigation { Pending = true, Allowed = false };
        recovery = new CarrotNavigationRecovery(ticks.Enqueue,errors.Add);
        recovery.Stop(nav.Adapter);
        nav.Pending=false;
        ticks.Dequeue()();
        Check(!nav.Allowed && !recovery.IsDraining,
            "Cleanup must preserve a movement lock that was already disabled by the user.");

        nav = new PendingNavigation { Running = true, Allowed = true };
        recovery = new CarrotNavigationRecovery(ticks.Enqueue,errors.Add);
        recovery.Stop(nav.Adapter);
        Check(!recovery.IsDraining && !nav.Running && nav.Allowed && nav.CancelCount == 0 && ticks.Count == 0,
            "Stopping a completed walking route must not reload navmesh or freeze unrelated later movement.");

        nav = new PendingNavigation { Pending = true, Allowed = true, FailCancel = true };
        recovery = new CarrotNavigationRecovery(ticks.Enqueue,errors.Add);
        recovery.Stop(nav.Adapter);
        Check(!recovery.IsDraining && nav.Allowed && errors.Count == 1 && ticks.Count == 0,
            "An IPC failure must be reported and must not leave the game's movement permission disabled.");
        Console.WriteLine("Carrot navigation integration: pending query, late completion, repeated stop, permission restoration and IPC failure passed.");
    }

    private sealed class PendingNavigation
    {
        public bool Pending;
        public bool Running;
        public bool Allowed;
        public bool FailCancel;
        public int CancelCount;
        public bool CanMove => Running && Allowed;
        public readonly VNavmesh Adapter;

        public PendingNavigation()
        {
            Adapter=(VNavmesh)RuntimeHelpers.GetUninitializedObject(typeof(VNavmesh));
            Set("Stop",(Action)(() => Running=false));
            Set("IsSimpleMoveInProgress",(Func<bool>)(() => Pending));
            Set("IsPathfinding",(Func<bool>)(() => Pending));
            Set("IsMovementAllowed",(Func<bool>)(() => Allowed));
            Set("SetMovementAllowed",(Action<bool>)(value => Allowed=value));
            Set("CancelAllPathfinds",(Action)(() =>
            {
                CancelCount++;
                if (FailCancel) throw new InvalidOperationException("Simulated unavailable cancellation IPC.");
            }));
        }

        private void Set(string field, object value) =>
            typeof(VNavmesh).GetField(field,BindingFlags.Instance|BindingFlags.Public)!.SetValue(Adapter,value);
    }
}
