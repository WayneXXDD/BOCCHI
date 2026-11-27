using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BOCCHI.Modules.Carrots;
using BOCCHI.Pathfinding;

public static class CarrotLifecycleChecks
{
    private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        // Drive the real CarrotHunt pause/resume and CarrotsModule cleanup. Only
        // framework services and native movement teardown are replaced off-game.
        var svc = Assembly.Load("ECommons").GetType("ECommons.DalamudServices.Svc", true)!;
        var services = new Dictionary<PropertyInfo, object?>();
        uint territory = 1346;
        bool dead = true;
        bool transitioning = false;
        void Service(string name, Func<MethodInfo, object?[]?, object?> handler)
        {
            var property = svc.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;
            services[property] = property.GetValue(null);
            property.SetValue(null, AuditServiceProxy.Create(property.PropertyType, handler));
        }

        try
        {
            Service("Log", (method,args) => AuditServiceProxy.Default(method.ReturnType));
            Service("ClientState", (method,args) => method.Name == "get_TerritoryType"
                ? territory : AuditServiceProxy.Default(method.ReturnType));
            object? player = null;
            Service("Objects", (method,args) =>
            {
                if (method.Name != "get_LocalPlayer") return AuditServiceProxy.Default(method.ReturnType);
                return player ??= AuditServiceProxy.Create(method.ReturnType, (member,values) =>
                    member.Name == "get_IsDead" ? dead : AuditServiceProxy.Default(member.ReturnType));
            });
            Service("Condition", (method,args) => method.Name == "get_Item"
                ? transitioning : AuditServiceProxy.Default(method.ReturnType));

            var hunt = HeadlessCarrotHunt.CreateRunning();
            var module = (CarrotsModule)RuntimeHelpers.GetUninitializedObject(typeof(CarrotsModule));
            typeof(CarrotsModule).GetField("hunter", InstanceFlags)!.SetValue(module,hunt);
            hunt.Update(); // Death: the actual production Update must pause, keeping nodes 2 and 3.
            Check(hunt.IsPaused && !hunt.IsRunning, "Death must pause the active North Horn carrot tour.");
            var deathCleanup = typeof(CarrotsModule).GetMethod("StopHuntForDeath",InstanceFlags)
                ?? typeof(CarrotsModule).GetMethod("StopHunt",InstanceFlags)!;
            deathCleanup.Invoke(module,null);
            Check(hunt.IsPaused && !hunt.IsRunning,
                "Regression: automator death cleanup erased the paused carrot tour, preventing resurrection resume.");
            deathCleanup.Invoke(module,null);
            Check(hunt.IsPaused, "Repeated death cleanup must preserve the same pending tour.");

            var resume = typeof(CarrotHunt).GetMethod("ResumeAfterDeathIfReady",InstanceFlags);
            Check(resume != null, "The resurrection gate must be independently testable without native movement.");
            dead = false;
            transitioning = true;
            resume!.Invoke(hunt,null);
            Check(hunt.IsPaused && !hunt.IsRunning, "Loading after Return must not resume movement early.");
            transitioning = false;
            resume.Invoke(hunt,null);
            Check(hunt.IsRunning && !hunt.IsPaused && hunt.RemainingOnResume.SequenceEqual(new uint[] { 2,3 }),
                "Resurrection must replan only unfinished pads, not restart visited pads.");

            // A manual stop after death must permanently cancel automatic resume.
            dead = true;
            hunt = HeadlessCarrotHunt.CreateRunning();
            typeof(CarrotsModule).GetField("hunter", InstanceFlags)!.SetValue(module,hunt);
            hunt.Update();
            deathCleanup.Invoke(module,null);
            module.StopHunt();
            dead = false;
            resume.Invoke(hunt,null);
            Check(!hunt.IsRunning && !hunt.IsPaused && hunt.RemainingOnResume.Count == 0,
                "Stop must win over a pending automatic resurrection resume.");

            territory = 1252;
            dead = true;
            hunt = HeadlessCarrotHunt.CreateRunning();
            typeof(CarrotsModule).GetField("hunter", InstanceFlags)!.SetValue(module,hunt);
            deathCleanup.Invoke(module,null);
            Check(!hunt.IsRunning && !hunt.IsPaused,
                "South Horn must retain its previous death-stop behavior.");

            // A failed cleanup must stop this hunt; it must not automatically restart after a death.
            territory = 1346;
            dead = false;
            hunt = HeadlessCarrotHunt.CreateRunning();
            var failedRecovery = (CarrotNavigationRecovery)typeof(CarrotHunt).GetField("navigationRecovery",InstanceFlags)!.GetValue(hunt)!;
            typeof(CarrotNavigationRecovery).GetProperty("HasFailed",InstanceFlags)!.SetValue(failedRecovery,true);
            hunt.Update();
            Check(!hunt.IsRunning && !hunt.IsPaused,"A vnavmesh cleanup failure must stop only the carrot hunt.");
            hunt.Start();
            Check(hunt.IsRunning && !failedRecovery.HasFailed,"Manual Start must clear the previous cleanup failure.");
            hunt.Stop();

            var source = System.IO.File.ReadAllText("BOCCHI/Modules/Automator/AutomatorModule.cs");
            var start = source.IndexOf("private void StopLocalAutomationForDeath()",StringComparison.Ordinal);
            var end = source.IndexOf("private void DrainMovementProvidersForDeath()",start,StringComparison.Ordinal);
            Check(source[start..end].Contains("StopLocalAutomation(preserveNorthHornCarrotForDeath: true)",StringComparison.Ordinal),
                "The real automator death handler must select the resume-preserving cleanup.");
            Console.WriteLine("Carrot integration: death cleanup, repeated cleanup, loading gate, unfinished-pad resume, manual stop and South Horn isolation passed.");
        }
        finally
        {
            foreach (var pair in services) pair.Key.SetValue(null,pair.Value);
        }
    }

    private sealed class HeadlessCarrotHunt : CarrotHunt
    {
        private HeadlessCarrotHunt() : base(null!) { }
        public static HeadlessCarrotHunt CreateRunning()
        {
            var hunt=(HeadlessCarrotHunt)RuntimeHelpers.GetUninitializedObject(typeof(HeadlessCarrotHunt));
            typeof(CarrotHunt).GetField("navigationRecovery",InstanceFlags)!.SetValue(
                hunt,new CarrotNavigationRecovery(work => { },exception => throw exception));
            hunt.running=true;
            hunt.stopwatch=Stopwatch.StartNew();
            hunt.Steps=new List<PathfinderStep> {
                PathfinderStep.WalkToDestination(1),PathfinderStep.WalkToDestination(2),PathfinderStep.WalkToDestination(3)
            };
            hunt.stepIndex=1;
            foreach (var name in new[] { "dynamicallyPlannedNodes","recoveredNodeAethernets" })
            {
                var field=typeof(Hunter).GetField(name,InstanceFlags)!;
                field.SetValue(hunt,Activator.CreateInstance(field.FieldType));
            }
            return hunt;
        }

        public IReadOnlyCollection<uint> RemainingOnResume =>
            (IReadOnlyCollection<uint>?)typeof(Hunter).GetField("resumeNodeIds",InstanceFlags)!.GetValue(this) ?? Array.Empty<uint>();

        protected override void Teardown()
        {
            running=false;
            pathfinder=null;
            Steps.Clear();
            stepIndex=0;
        }
    }
}

public class AuditServiceProxy : DispatchProxy
{
    public Func<MethodInfo,object?[]?,object?> Handler = null!;
    public static object Create(Type service, Func<MethodInfo,object?[]?,object?> handler)
    {
        var proxy=DispatchProxy.Create(service,typeof(AuditServiceProxy));
        ((AuditServiceProxy)proxy).Handler=handler;
        return proxy;
    }
    public static object? Default(Type type) => type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type);
    protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!,args);
}
