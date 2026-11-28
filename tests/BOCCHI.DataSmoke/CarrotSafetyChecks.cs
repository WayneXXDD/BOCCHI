using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using BOCCHI;
using BOCCHI.Modules.Carrots;
using Newtonsoft.Json;

public static class CarrotSafetyChecks
{
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException("Carrot safety: " + message); }
    private sealed class Host : ICarrotSafetyHost
    {
        public bool Paused, Busy, Ready = true, AllowReturn = true;
        public int Pauses, Resumes, Deaths, Stops, Suppressions, Sprints, Requests;
        public readonly List<Vector3> Moves = [];
        public Vector3? Danger, Extension;
        public void PauseSearch() { Paused = true; Pauses++; }
        public void ResumeSearch(Vector3? danger) { Paused = false; Resumes++; Danger = danger; }
        public void SuspendForDeath() { Deaths++; Busy = false; }
        public void StopMovement() { Stops++; Busy = false; }
        public bool NavigationBusy => Busy;
        public bool NavigationReady => Ready;
        public void MoveTo(Vector3 p) { Moves.Add(p); Busy = true; }
        public Vector3? FindEscapeExtension(Vector3 position, IReadOnlyList<Vector3> attackers, Vector3 danger, IReadOnlyList<Vector3> blocked) =>
            Extension is { } p && !blocked.Contains(p) ? p : null;
        public void SuppressCombat() => Suppressions++;
        public void Sprint() => Sprints++;
        public bool RequestDeathReturn() { Requests++; return AllowReturn; }
        public void Log(string message) { }
    }
    public static void Run()
    {
        var settings = new CarrotSafetySettings(true, true, 5, true);
        var host = new Host();
        long now = 0;
        var safety = new CarrotSafetyController(host, () => now);
        CarrotSafetyFrame Frame(Vector3 p, bool combat = false, bool dead = false, bool loading = false, bool mounted = true)
            => new(true, host.Paused, dead, loading, combat, mounted, p, [new(35,0,0)], new(-200,0,0));
        foreach (var x in new[] { 0, 10, 20, 30 }) { now += 500; Check(!safety.Update(Frame(new(x,0,0)), settings), "Normal search must not be intercepted."); }
        var f = Frame(new(32,0,0), combat:true);
        Check(safety.Update(f,settings) && host.Paused && host.Pauses == 1 && host.Moves.Last() == new Vector3(20,0,0)
            && host.Suppressions == 1 && host.Sprints == 0, "Mounted aggro must immediately retrace a travelled waypoint without dismounting or fighting.");
        now += 11_000;
        safety.Update(Frame(new(21,0,0),combat:true),settings);
        Check(host.Pauses == 1 && host.Resumes == 0 && safety.Phase == CarrotSafetyPhase.Retreating,
            "Chase longer than ten seconds must keep retreating, not hand off to combat.");

        now += 100; safety.Update(Frame(new(20,0,0)),settings);
        Check(host.Resumes == 0 && safety.Phase == CarrotSafetyPhase.Settling, "A single out-of-combat tick must not resume item use.");
        now += 2000; safety.Update(Frame(new(20,0,0),combat:true,mounted:false),settings);
        Check(host.Sprints > 0 && host.Resumes == 0, "Re-aggro resets the settling period; on-foot retreat may Sprint.");
        now += 100; safety.Update(Frame(new(20,0,0)),settings);
        now += 2999; safety.Update(Frame(new(20,0,0)),settings);
        Check(host.Resumes == 0,"Must wait the full stable three seconds.");
        now += 1; safety.Update(Frame(new(20,0,0)),settings);
        Check(host.Resumes == 1 && !host.Paused && host.Danger == new Vector3(35,0,0),
            "Stable de-aggro resumes exactly once and passes the real danger position to pad deferral.");

        // Death must work without an automator running and respect the seconds timer.
        safety.Cancel();
        now += 100; safety.Update(Frame(new(20,0,0),dead:true),settings);
        Check(host.Deaths == 1 && host.Requests == 0,"Death immediately suspends search, keeping the pending tour.");
        now += 4999; safety.Update(Frame(new(20,0,0),dead:true),settings);
        Check(host.Requests == 0,"Do not Return before the requested delay.");
        now += 1; safety.Update(Frame(new(20,0,0),dead:true),settings);
        Check(host.Requests == 1 && safety.CanConfirmReturn(true) && !safety.CanConfirmReturn(false),
            "The owned dead-player request may be confirmed, never a living player's dialog.");
        safety.ConfirmedReturn();
        Check(!safety.CanConfirmReturn(true),"Each request can be confirmed only once.");
        now += 9999; safety.Update(Frame(new(20,0,0),dead:true),settings);
        Check(host.Requests == 1,"Return retry is bounded, not issued each frame.");
        now += 1; safety.Update(Frame(new(20,0,0),dead:true),settings);
        Check(host.Requests == 2,"Still-dead Return failures retry after ten seconds.");
        int resumes = host.Resumes;
        now += 100; safety.Update(Frame(new(-200,0,0),loading:true),settings);
        now += 10_000; safety.Update(Frame(new(-200,0,0),loading:true),settings);
        Check(host.Resumes == resumes && !safety.CanConfirmReturn(true),"Loading must cancel confirmation eligibility and block resume.");
        safety.Update(Frame(new(-200,0,0)) with { ReadyForRevival = false },settings);
        now += 5000;
        Check(host.Resumes == resumes,"Revival animation or casting must not resume movement.");
        safety.Update(Frame(new(-200,0,0)),settings);
        now += 3000; safety.Update(Frame(new(-200,0,0)),settings);
        Check(host.Resumes == resumes+1 && safety.Phase == CarrotSafetyPhase.Idle,"Revival resumes only after loading and stable recovery.");

        // Cancel/Stop, disabled recovery, manual pause and resume-off all take priority.
        safety.Cancel(); host.Paused = false;
        settings = settings with { AutoReturn = false };
        safety.Update(Frame(Vector3.Zero,dead:true),settings); now += 60_000;
        safety.Update(Frame(Vector3.Zero,dead:true),settings);
        Check(host.Requests == 2 && !safety.CanConfirmReturn(true),"AutoReturn off must never issue or confirm a Return.");
        safety.Cancel(); host.Paused = true; settings = settings with { AutoReturn = true };
        safety.Update(Frame(Vector3.Zero,dead:true),settings); now += 60_000;
        safety.Update(Frame(Vector3.Zero,dead:true),settings);
        Check(host.Requests == 2,"A manually paused hunt must not trigger automatic death Return.");
        safety.Cancel(); host.Paused = false; settings = settings with { ResumeAfterDeath = false };
        safety.Update(Frame(Vector3.Zero,dead:true),settings);
        safety.Update(Frame(Vector3.Zero),settings); now += 3000;
        safety.Update(Frame(Vector3.Zero),settings);
        Check(host.Paused && !safety.Holding,"Resume-after-death off leaves a manual pause for the user.");
        safety.Cancel(); host.Paused = false; settings = new(true,true,5,true);
        safety.Update(Frame(Vector3.Zero,dead:true),settings); now += 5000;
        safety.Update(Frame(Vector3.Zero,dead:true),settings);
        safety.Cancel();
        Check(!safety.CanConfirmReturn(true) && !safety.Holding,"Stop must clear late confirmation and automatic resume.");
        int before = host.Requests;
        safety.Update(Frame(Vector3.Zero,dead:true) with { Running = false },settings);
        Check(host.Requests == before,"Stopped hunts do no recovery work.");

        // No movement progress: replan then advance, while good sideways motion does not count as stuck.
        host = new Host(); safety = new(host,()=>now);
        for(int x=0;x<=30;x+=10) { now+=500; safety.Update(Frame(new(x,0,0)),settings); }
        safety.Update(Frame(new(32,0,0),combat:true),settings);
        var first = host.Moves.Last();
        now+=6000; safety.Update(Frame(new(32,0,0),combat:true),settings);
        now+=500; safety.Update(Frame(new(32,0,0),combat:true),settings);
        now+=5500; safety.Update(Frame(new(32,0,0),combat:true),settings);
        now+=500; safety.Update(Frame(new(32,0,0),combat:true),settings);
        Check(host.Moves.Last()!=first,"A blocked escape waypoint must not be retried forever.");
        safety.Cancel(); host.Paused = false;
        Check(!safety.Update(Frame(Vector3.Zero,combat:true),settings with { Flee=false }) && host.Pauses == 1,
            "Disabling retreat leaves legacy retaliation responsible for combat.");

        host = new Host { Extension = new(80,0,0) }; safety = new(host,()=>now);
        for(int x=0;x<=30;x+=10) { now+=500; safety.Update(Frame(new(x,0,0)),settings); }
        safety.Update(Frame(new(32,0,0),combat:true) with { Attackers = [new(25,0,0)] },settings);
        Check(host.Moves.Last()==new Vector3(80,0,0),
            "Do not reverse straight into an attacker behind the player when a projected escape point exists.");
        host.Busy=false;
        safety.Update(Frame(new(80,0,0),combat:true) with { Attackers=[new(70,0,0)] },settings);
        host.Extension=new(125,0,0); now+=2500;
        safety.Update(Frame(new(80,0,0),combat:true) with { Attackers=[new(70,0,0)] },settings);
        Check(host.Moves.Last()==new Vector3(125,0,0),"If still chased at an escape point, extend the route instead of waiting there.");

        safety.Cancel(); host.Paused=false; host.AllowReturn=false;
        safety.Update(Frame(Vector3.Zero,dead:true),settings); now+=5000;
        safety.Update(Frame(Vector3.Zero,dead:true),settings);
        Check(!safety.CanConfirmReturn(true),"A pre-existing dialog must not grant a death-return confirmation token.");
        safety.Cancel(); host.Paused=false;
        safety.Update(Frame(Vector3.Zero,dead:true),settings);
        int pauseCount=host.Pauses;
        safety.Update(Frame(Vector3.Zero,combat:true),settings);
        Check(safety.Phase==CarrotSafetyPhase.Retreating && host.Pauses==pauseCount+1,
            "Revival in a hostile area must escape immediately, not stand still waiting for combat to end.");
        safety.Cancel();

        host.Paused=false;
        Check(!safety.Update(Frame(Vector3.Zero) with { ReadyForRevival=false },settings),
            "The revival readiness gate must not swallow normal Fortune Carrot casting ticks.");

        var restored = JsonConvert.DeserializeObject<Config>("{\"Version\":5,\"CarrotsConfig\":{\"RepeatCarrotHunt\":true,\"ScoutWithoutCarrots\":true},\"MountConfig\":{\"Mount\":123}}")!;
        Check(restored.CarrotsConfig.FleeInsteadOfFight && restored.CarrotsConfig.AutoReturnOnCarrotDeath
            && restored.CarrotsConfig.CarrotDeathReturnSeconds==5 && restored.CarrotsConfig.ResumeCarrotAfterDeath
            && restored.CarrotsConfig.RepeatCarrotHunt && restored.CarrotsConfig.ScoutWithoutCarrots && restored.MountConfig.Mount==123,
            "Old configs retain all saved choices and get the new safe defaults without manual migration.");
        Console.WriteLine("Carrot safety: retreat, stable de-aggro, re-aggro, blocked route, death delay/retry, loading, manual pause/stop, disabled options and old settings passed.");
    }
}
