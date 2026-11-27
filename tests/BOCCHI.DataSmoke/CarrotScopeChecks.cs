using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using BOCCHI;
using BOCCHI.Modules.Automator;
using BOCCHI.Modules.Carrots;
using BOCCHI.Modules.MobFarmer;
using BOCCHI.Modules.Treasure;
using BOCCHI.Pathfinding;
using Ocelot;
using Ocelot.Modules;

public static class CarrotScopeChecks
{
    private const BindingFlags Fields=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static void Check(bool value,string message)
    {
        if(!value) throw new InvalidOperationException(message);
    }
    private static T Empty<T>() where T:class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static void Set(object target,string name,object value)
    {
        for(Type? type=target.GetType();type!=null;type=type.BaseType)
        {
            var field=type.GetField(name,Fields|BindingFlags.DeclaredOnly)
                ?? type.GetField("<"+name+">k__BackingField",Fields|BindingFlags.DeclaredOnly);
            if(field!=null){field.SetValue(target,value);return;}
        }
        throw new MissingFieldException(target.GetType().FullName,name);
    }

    public static void Run()
    {
        var ticks=new Queue<Action>();
        var errors=new List<Exception>();
        long now=100;
        var recovery=new CarrotNavigationRecovery(ticks.Enqueue,errors.Add,()=>now);
        var hunt=Empty<CarrotHunt>();
        Set(hunt,"navigationRecovery",recovery);
        var carrots=Empty<CarrotsModule>();
        Set(carrots,"hunter",hunt);

        var treasure=Empty<TreasureModule>();
        var treasureHunt=Empty<TreasureHunt>();
        Set(treasure,"hunter",treasureHunt);
        var farmer=Empty<Farmer>();
        var farmerModule=Empty<MobFarmerModule>();
        Set(farmerModule,"Farmer",farmer);

        var modules=new ModuleManager();
        var registry=(IList)typeof(ModuleManager).GetField("modules",Fields)!.GetValue(modules)!;
        registry.Add(carrots); registry.Add(treasure); registry.Add(farmerModule);
        var plugin=Empty<Plugin>();
        typeof(OcelotPlugin).GetField("Modules",Fields)!.SetValue(plugin,modules);
        var automator=Empty<AutomatorModule>();
        Set(automator,"Plugin",plugin);
        var automation=Empty<Automator>();
        Set(automation,"ManagedHunt",new ManagedTreasureHunt());
        Set(automator,"automator",automation);

        Check(!carrots.OwnsNavigation && !automator.IsIndependentNavigationRunning,
            "An idle carrot module must not block normal automatic FATE/CE work.");

        // Exercise the real automator getter with its real module registry.
        Set(hunt,"running",true);
        Check(automator.IsIndependentNavigationRunning,"An active carrot hunt must own navigation.");
        Set(hunt,"running",false);

        Set(treasureHunt,"running",true);
        Check(automator.IsIndependentNavigationRunning,"Independent treasure navigation must retain its old ownership.");
        Set(treasureHunt,"running",false);
        typeof(Farmer).GetProperty("Running",Fields)!.SetValue(farmer,true);
        Check(automator.IsIndependentNavigationRunning,"Mob farming must retain its old ownership when carrots are off.");
        typeof(Farmer).GetProperty("Running",Fields)!.SetValue(farmer,false);

        bool pending=true,allowed=true;
        var navigation=(Ocelot.IPC.VNavmesh)RuntimeHelpers.GetUninitializedObject(typeof(Ocelot.IPC.VNavmesh));
        void Field(string name,object value)=>typeof(Ocelot.IPC.VNavmesh).GetField(name,Fields)!.SetValue(navigation,value);
        Field("Stop",(Action)(()=>{}));
        Field("IsSimpleMoveInProgress",(Func<bool>)(()=>pending));
        Field("IsPathfinding",(Func<bool>)(()=>pending));
        Field("IsMovementAllowed",(Func<bool>)(()=>allowed));
        Field("SetMovementAllowed",(Action<bool>)(value=>allowed=value));
        Field("CancelAllPathfinds",(Action)(()=>{}));

        recovery.Stop(navigation);
        Check(!carrots.IsHuntRunning && carrots.OwnsNavigation && automator.IsIndependentNavigationRunning && !allowed,
            "Automatic FATE/CE work must wait while the stopped carrot route is still draining.");
        now+=1000;
        ticks.Dequeue()();
        Check(automator.IsIndependentNavigationRunning && !allowed,
            "The handoff gate must remain active until cleanup completes.");

        pending=false;
        var lastCallback=ticks.Dequeue();
        lastCallback();
        Check(!carrots.OwnsNavigation && !automator.IsIndependentNavigationRunning && allowed && errors.Count==0,
            "Normal automation must be released after carrot cleanup finishes.");
        lastCallback();
        Check(allowed && ticks.Count==0,"A stale completed cleanup callback must not acquire navigation again.");

        // A nonresponding vnavmesh must not freeze movement or queue callbacks forever.
        pending=true;
        recovery.Stop(navigation);
        now+=CarrotNavigationRecovery.MaxDrainMilliseconds-1;
        ticks.Dequeue()();
        Check(recovery.IsDraining && !allowed,"The cancellation grace period must be honored.");
        now++;
        ticks.Dequeue()();
        Check(!recovery.IsDraining && recovery.HasFailed && allowed && ticks.Count==0 &&
              errors.Count==1 && errors[0] is TimeoutException && !automator.IsIndependentNavigationRunning,
            "Cancellation timeout must restore movement, end cleanup, and release other automatic modes.");
        recovery.Stop(navigation);
        Check(allowed && !recovery.IsDraining && ticks.Count==0,
            "Cleanup after failure must not start another movement freeze.");
        recovery.ResetFailure();
        pending=false;
        recovery.Stop(navigation);
        Check(!recovery.HasFailed && allowed,"A manual retry must be able to start with a cleared failure state.");

        // Other hunters must still use the original generic handlers by default.
        var travel=typeof(Hunter).GetMethod("HandleNodeTravel",Fields)!;
        var transit=typeof(Hunter).GetMethod("OnTransitFailure",Fields)!;
        var reset=typeof(Hunter).GetMethod("OnNodeNavigationReset",Fields)!;
        Check(travel.Invoke(treasureHunt,new object[]{1u,System.Numerics.Vector3.Zero,System.Numerics.Vector3.Zero})==null &&
              transit.Invoke(treasureHunt,new object[]{"test failure"}) is false,
            "Non-carrot treasure hunts must retain the original travel and transit failure handlers.");
        reset.Invoke(treasureHunt,null);
        Console.WriteLine("Carrot scope: real automator handoff, independent treasure/farmer ownership, idle isolation, bounded cleanup timeout and legacy Hunter defaults passed.");
    }
}
