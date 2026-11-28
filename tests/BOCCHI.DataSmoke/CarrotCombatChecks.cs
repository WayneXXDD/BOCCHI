using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using BOCCHI;
using BOCCHI.Modules.Carrots;
using BOCCHI.Pathfinding;

public static class CarrotCombatChecks
{
    private const BindingFlags Fields = BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static void Check(bool value,string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var svc = Assembly.Load("ECommons").GetType("ECommons.DalamudServices.Svc",true)!;
        var saved = new Dictionary<PropertyInfo,object?>();
        uint territory = 1346;
        bool inCombat = true;
        void Service(string name,Func<MethodInfo,object?[]?,object?> handle)
        {
            var property=svc.GetProperty(name,BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)!;
            saved[property]=property.GetValue(null);
            property.SetValue(null,AuditServiceProxy.Create(property.PropertyType,handle));
        }
        var handler=typeof(CarrotHunt).GetMethod("HandleCombatDefense",Fields)!;
        bool Tick(TestHunt hunt)=>(bool)handler.Invoke(hunt,null)!;
        try
        {
            Service("Log",(method,args)=>AuditServiceProxy.Default(method.ReturnType));
            Service("ClientState",(method,args)=>method.Name=="get_TerritoryType"?territory:AuditServiceProxy.Default(method.ReturnType));
            Service("Condition",(method,args)=>method.Name=="get_Item" && args?[0]?.ToString()=="InCombat"
                ? inCombat : AuditServiceProxy.Default(method.ReturnType));

            var hunt=TestHunt.Create();
            var module=(CarrotsModule)RuntimeHelpers.GetUninitializedObject(typeof(CarrotsModule));
            typeof(CarrotsModule).GetField("hunter",Fields)!.SetValue(module,hunt);
            Check(Tick(hunt) && hunt.IsCombatDefenseRunning && !hunt.IsRunning && hunt.DefenseTicks==1
                  && module.OwnsNavigation,
                "Combat must pause the real hunt, begin defense, and keep other automatic navigation suspended.");
            Tick(hunt);
            Check(hunt.DefenseTicks==2 && hunt.Teardowns==1,
                "Repeated combat ticks must not discard or repeatedly pause the unfinished route.");
            inCombat=false;
            Check(!Tick(hunt) && hunt.IsRunning && !hunt.IsPaused
                  && hunt.Remaining.SequenceEqual(new uint[]{2,3}) && hunt.Releases==1,
                "Leaving combat must release combat control and resume only the unfinished carrots.");

            inCombat=true;
            hunt=TestHunt.Create();
            typeof(CarrotsModule).GetField("hunter",Fields)!.SetValue(module,hunt);
            Tick(hunt);
            module.StopHunt();
            inCombat=false;
            Tick(hunt);
            Check(!hunt.IsRunning && !hunt.IsPaused && !module.OwnsNavigation && hunt.Releases==1,
                "Manual stop during defense must cancel automatic resume and release the combat owner.");

            inCombat=true;
            hunt=TestHunt.Create();
            Tick(hunt);
            Check(hunt.PauseForDeath() && !hunt.IsCombatDefenseRunning && hunt.IsPaused,
                "Death during a fight must convert the same pause without dropping remaining carrots.");
            typeof(CarrotHunt).GetMethod("ResumeAfterDeathIfReady",Fields); // Existing resurrection tests cover its native-service gate.
            hunt.Resume();
            Check(hunt.Remaining.SequenceEqual(new uint[]{2,3}) && hunt.Releases==1,
                "Death after defense must preserve the exact unfinished route.");

            hunt=TestHunt.Create();
            hunt.Pause(Hunter.ManualPauseReason);
            Check(!Tick(hunt) && hunt.DefenseTicks==0 && hunt.IsPaused,
                "A manually paused hunt must not start fighting or automatically resume.");

            inCombat=true;
            hunt=TestHunt.Create(planned:true);
            var originalPlanner=hunt.Planner;
            var originalOrder=hunt.Walks.ToArray();
            Tick(hunt);
            inCombat=false;
            Tick(hunt);
            Check(hunt.IsRunning && ReferenceEquals(hunt.Planner,originalPlanner)
                  && hunt.Index==1 && hunt.Walks.SequenceEqual(originalOrder),
                "Combat resume must restore the current walking node and original order without rebuilding the tour.");
            var transit=typeof(CarrotHunt).GetMethod("ShouldUseInitialTransit",Fields)!;
            Check(transit.Invoke(hunt,new object[]{3u}) is false
                  && transit.Invoke(hunt,new object[]{2u}) is true,
                "Resume must not repeat Return/teleport for an already-started walking leg; later nodes keep normal planning.");
            inCombat=true;
            Tick(hunt);
            Check(hunt.PauseForDeath(),"Death after a preserved walk must still pause.");
            hunt.Resume();
            Check(hunt.Planner==null && hunt.Remaining.SequenceEqual(new uint[]{3,2}),
                "Resurrection must discard the old walking snapshot and replan unfinished nodes from the new location.");

            territory=1252;
            hunt=TestHunt.Create();
            Check(!Tick(hunt) && hunt.IsRunning && hunt.DefenseTicks==0,
                "South Horn and other modes keep their existing combat behavior.");

            CheckTargets();
            Console.WriteLine("Carrot combat: real pause/resume, navigation ownership, repeated combat, manual stop, death, South Horn isolation and attacker-only targeting passed.");
        }
        finally
        {
            foreach(var pair in saved) pair.Key.SetValue(null,pair.Value);
        }
    }

    private static void CheckTargets()
    {
        var method=typeof(CarrotCombatTargets).GetMethod("FindAttacker")!;
        var npcType=method.GetParameters()[2].ParameterType.GetGenericArguments()[0];
        const ulong player=123;
        object Enemy(ulong id,ulong target,float distance,bool dead=false,bool targetable=true,uint hp=100) =>
            AuditServiceProxy.Create(npcType,(member,args)=>member.Name switch {
                "get_GameObjectId"=>id, "get_TargetObjectId"=>target, "get_Position"=>new Vector3(distance,0,0),
                "get_IsDead"=>dead, "get_IsTargetable"=>targetable, "get_CurrentHp"=>hp,
                _=>AuditServiceProxy.Default(member.ReturnType)
            });
        var nearbyUnrelated=Enemy(1,999,1);
        var first=Enemy(2,player,10);
        var current=Enemy(3,player,20);
        var dead=Enemy(4,player,2,true);
        var untargetable=Enemy(5,player,2,targetable:false);
        var tooFar=Enemy(6,player,60);
        var emptyHp=Enemy(7,player,2,hp:0);
        object? Find(ulong playerId,ulong? target,params object[] candidates)
        {
            var array=Array.CreateInstance(npcType,candidates.Length);
            for(int i=0;i<candidates.Length;i++) array.SetValue(candidates[i],i);
            return method.Invoke(null,new object?[]{playerId,Vector3.Zero,array,target});
        }
        Check(ReferenceEquals(Find(player,1,nearbyUnrelated,first,current,dead,untargetable,tooFar,emptyHp),first),
            "Pick the nearest actual attacker, not an unrelated nearby monster.");
        Check(ReferenceEquals(Find(player,3,first,current),current),
            "Keep the current attacker instead of oscillating targets.");
        Check(Find(player,null,nearbyUnrelated,dead,untargetable,tooFar,emptyHp)==null
              && Find(0,null,first)==null,
            "No eligible attacker or no local player means no automatic pull.");
    }

    private sealed class TestHunt : CarrotHunt
    {
        private TestHunt():base(null!) { }
        public int DefenseTicks,Teardowns,Releases;
        private bool owned;
        public static TestHunt Create(bool planned=false)
        {
            var hunt=(TestHunt)RuntimeHelpers.GetUninitializedObject(typeof(TestHunt));
            hunt.running=true;
            hunt.stopwatch=Stopwatch.StartNew();
            hunt.Steps=[PathfinderStep.WalkToDestination(1),PathfinderStep.WalkToDestination(2),PathfinderStep.WalkToDestination(3)];
            hunt.stepIndex=1;
            if(planned)
            {
                hunt.Steps=[PathfinderStep.WalkToDestination(9),PathfinderStep.WalkToDestination(3),PathfinderStep.WalkToDestination(2)];
                hunt.pathfinder=new StablePathfinder();
            }
            typeof(CarrotHunt).GetField("navigationRecovery",Fields)!.SetValue(hunt,
                new CarrotNavigationRecovery(_=>{},error=>throw error));
            foreach(var name in new[]{"dynamicallyPlannedNodes","recoveredNodeAethernets"})
            {
                var field=typeof(Hunter).GetField(name,Fields)!;
                field.SetValue(hunt,Activator.CreateInstance(field.FieldType));
            }
            return hunt;
        }
        public int Index => stepIndex;
        public IPathfinder? Planner => pathfinder;
        public IEnumerable<uint> Walks => Steps.Select(step=>step.NodeId);
        public IReadOnlyCollection<uint> Remaining =>
            (IReadOnlyCollection<uint>?)typeof(Hunter).GetField("resumeNodeIds",Fields)!.GetValue(this) ?? Array.Empty<uint>();
        protected override void UpdateCombatDefense() { DefenseTicks++; owned=true; }
        public override void ReleaseCombatDefense() { if(owned) { Releases++; owned=false; } }
        protected override void Teardown() { Teardowns++; running=false; pathfinder=null; Steps.Clear(); stepIndex=0; }
    }
    private sealed class StablePathfinder : IPathfinder
    {
        public PathfinderState State => PathfinderState.PathfindingDone;
        public IReadOnlyCollection<uint> KnownNodeIds => new uint[]{9,3,2};
        public bool TryGetNodePosition(uint nodeId,out Vector3 position) { position=new(nodeId*10,0,0); return true; }
        public System.Threading.Tasks.Task<List<PathfinderStep>> FindPath(Vector3 start,List<uint> nodes) =>
            throw new InvalidOperationException("A preserved combat route must not be recomputed.");
    }

}
