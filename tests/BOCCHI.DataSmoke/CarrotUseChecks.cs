using System;
using System.Numerics;
using BOCCHI.Modules.Carrots;

public static class CarrotUseChecks
{
    private static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var gate=new CarrotItemUseGate();
        int calls=0;
        bool Use() { calls++; return true; }
        // Reproduce 11:21:53: dismount succeeded, Sprint locked actions for
        // 640ms, and the old one-shot item call happened 52ms later.
        Check(!CarrotItemUsePolicy.Ready(false,false,false,false,false,0.588f),
            "The logged Sprint animation lock must block Fortune Carrot.");
        gate.Tick(10,false,false,52,Use);
        Check(calls==0 && gate.Attempts==0,"Waiting for Sprint must not spend a use attempt.");
        Check(CarrotItemUsePolicy.Ready(false,false,false,false,false,0),
            "The same player becomes eligible after the animation lock clears.");
        Check(gate.Tick(10,false,true,650,Use)==CarrotItemUseGate.Result.Waiting && calls==1,
            "Sending an item request must wait for evidence of use.");
        Check(gate.Tick(10,true,false,700,Use)==CarrotItemUseGate.Result.Confirmed && calls==1,
            "An item cast confirms use without a duplicate call.");

        foreach(var state in new[]{(true,false,false,false,false),(false,true,false,false,false),
            (false,false,true,false,false),(false,false,false,true,false),(false,false,false,false,true)})
            Check(!CarrotItemUsePolicy.Ready(state.Item1,state.Item2,state.Item3,state.Item4,state.Item5,0),
                "Mounted, transition, landing, casting and combat must all defer use.");
        Check(!CarrotItemUsePolicy.Ready(false,false,false,false,false,float.NaN),
            "An invalid animation-lock sample must never issue an item.");

        gate=new CarrotItemUseGate(); calls=0;
        gate.Tick(1,false,true,0,Use);
        Check(gate.Tick(0,false,true,1000,Use)==CarrotItemUseGate.Result.Confirmed && calls==1,
            "A short cast missed between ticks is confirmed by inventory consumption, including the last carrot.");
        gate=new CarrotItemUseGate(); calls=0;
        gate.Tick(10,false,true,0,Use);
        gate.Tick(10,false,true,2499,Use);
        Check(calls==1,"An unconfirmed request needs its full grace period.");
        gate.Tick(10,false,true,2500,Use);
        gate.Tick(10,false,true,5000,Use);
        Check(gate.Tick(10,false,true,7500,Use)==CarrotItemUseGate.Result.Failed && calls==3,
            "A rejected or silently ignored use must retry, then stop after three attempts.");
        gate.Tick(10,false,true,8000,Use);
        Check(calls==3,"Failure must not start an infinite item-use loop.");
        gate=new CarrotItemUseGate(); calls=0;
        Check(gate.Tick(0,false,true,0,Use)==CarrotItemUseGate.Result.NoItem && calls==0,
            "Empty inventory must never issue a native use request.");

        var travel=new CarrotTravelProgress();
        var watch=new CarrotWalkStuckWatch(new(TimeSpan.FromSeconds(10),TimeSpan.FromSeconds(18),2));
        var started=new DateTime(2026,11,28,11,24,44,DateTimeKind.Utc);
        // The log shows an accepted path walking away from the destination to
        // reach another floor. Distance-to-goal increases, but the player moves.
        for(int seconds=0;seconds<=20;seconds++)
        {
            if(travel.Observe(new Vector3(seconds*5,0,0),true)) watch.RestartProgress(started.AddSeconds(seconds));
            Check(watch.Tick(1,700+seconds*5,started.AddSeconds(seconds))==CarrotWalkStuckWatch.Action.None,
                "A moving detour must not be interrupted as a stationary wall stall.");
        }
        Check(watch.Tick(1,800,started.AddSeconds(30))==CarrotWalkStuckWatch.Action.Nudge,
            "A real stop after the detour still triggers bounded recovery.");
        travel.Reset();
        Check(!travel.Observe(Vector3.Zero,true) && !travel.Observe(new Vector3(0,4,0),true)
            && !travel.Observe(new Vector3(0.1f,0,0.1f),true),
            "Jumping in place and jitter are not walking progress.");
        Check(travel.Observe(new Vector3(3,0,0),true),"A meaningful horizontal move is progress.");
        Check(CarrotTravelProgress.DelayRemount(100,200,40)
            && !CarrotTravelProgress.DelayRemount(100,5100,40)
            && !CarrotTravelProgress.DelayRemount(100,200,100)
            && !CarrotTravelProgress.DelayRemount(null,200,40),
            "Briefly stay on foot after a nearby fight, while retaining normal mounting for distant travel.");

        Console.WriteLine("Carrot use/travel: recorded Sprint lock, delayed and missed casts, bounded retries, inventory confirmation, moving detours, true stalls and post-combat mount pacing passed.");
    }
}
