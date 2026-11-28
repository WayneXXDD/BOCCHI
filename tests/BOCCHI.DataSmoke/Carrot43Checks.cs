using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using BOCCHI;
using BOCCHI.Modules.Carrots.Upstream43;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Core = BOCCHI.Modules.Carrots.Upstream43.CarrotHunterService;

public static class Carrot43Checks
{
    private static readonly BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
    private static void Check(bool value,string message) { if(!value)throw new InvalidOperationException("Carrot43: "+message); }
    private static void Set(object o,string name,object? value) =>
        (o.GetType().GetField(name,Fields) ?? o.GetType().GetField("<"+name+">k__BackingField",Fields)
            ?? throw new MissingFieldException(name)).SetValue(o,value);
    private static T Get<T>(object o,string name) => (T)o.GetType().GetField(name,Fields)!.GetValue(o)!;
    public class Proxy : DispatchProxy
    {
        public Func<MethodInfo,object?[]?,object?> Handler=null!;
        protected override object? Invoke(MethodInfo? method,object?[]? args) => Handler(method!,args);
    }
    private static T Mock<T>(Func<MethodInfo,object?[]?,object?>? handler=null) where T:class
    {
        var proxy=DispatchProxy.Create<T,Proxy>();
        ((Proxy)(object)proxy).Handler=(method,args) =>
        {
            if(handler!=null) return handler(method,args);
            return method.ReturnType==typeof(void) ? null
                : method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null;
        };
        return proxy;
    }
    private sealed class Obj
    {
        public Vector3 Position;
        public ulong Id;
        public uint Base;
        public bool Dead;
        public IGameObject Object => Mock<IGameObject>((m,a)=>m.Name switch
        {
            "get_Position"=>Position, "get_GameObjectId"=>Id, "get_BaseId"=>Base,
            "get_IsDead"=>Dead, "get_ObjectKind"=>ObjectKind.EventObj, "IsValid"=>!Dead,
            "get_IsTargetable"=>true,
            _=>m.ReturnType.IsValueType ? Activator.CreateInstance(m.ReturnType) : null
        });
    }
    private sealed class Player : IPlayer
    {
        public Vector3 Position {get;set;}
        public bool Casting;
        public IPlayerCharacter? PlayerCharacter {get;}
        public Player()
        {
            PlayerCharacter=Mock<IPlayerCharacter>((m,a)=>m.Name switch
            {
                "get_Position"=>Position, "get_IsCasting"=>Casting, "get_GameObjectId"=>100ul,
                "get_EntityId"=>100u, "IsValid"=>true,
                _=>m.ReturnType.IsValueType ? Activator.CreateInstance(m.ReturnType) : null
            });
        }
        public bool IsCasting()=>Casting;
        public bool IsBetweenAreas()=>false;
        public Lumina.Excel.RowRef<Lumina.Excel.Sheets.ClassJob>? GetClassJob()=>null;
    }
    private sealed class Tracker : ICarrotTracker { public List<Carrot> Items=[]; public IReadOnlyList<Carrot> Carrots=>Items; }
    private sealed class Nav : IVNavmeshIpc,IPathfinder,ILifestreamIpc
    {
        public bool Ready=true,Moving;
        public int Requests,Stops;
        public Vector3 Target;
        public float Radius;
        public bool IsAvailable()=>true;
        public bool IsNavmeshReady()=>Ready;
        public bool IsPathfinding()=>false;
        public bool IsRunning()=>Moving;
        public void PathfindAndMoveCloseTo(Vector3 p,bool f,float r){Target=p;Radius=r;Requests++;Moving=true;}
        public void Stop(){Stops++;Moving=false;}
    }
    private sealed class Zone : IZone,IZoneProvider
    {
        public bool Active=true,Camp;
        public List<CarrotData> Pads=[];
        public ZoneId ZoneId=>ZoneId.NorthHorn;
        public ushort TerritoryType=>1346;
        public bool IsOccultCrescentZone()=>Active;
        public bool IsInBasecamp()=>Camp;
        public IZone GetZone()=>this;
        public AethernetData Main=new(){Id=5571,Position=new(800,250,800),Destination=new(802,250,802)};
        public List<AethernetData> GetAetherytes()=>[Main];
        public AethernetData GetMainAetheryte()=>Main;
        public Vector3 GetAetherytePosition()=>Main.Position;
        public List<CarrotData> GetCarrotData()=>Pads;
    }
    private sealed class Mode : IAutomationModeGuard { public int Starts; public void EnsureExclusive(AutomationMode m)=>Starts++; }
    private sealed class Manager : IChainManager
    {
        public int Managed,Cancelled;
        public List<ChainPlan> Plans=[];
        public TaskCompletionSource<ChainResult>? Pending;
        public Task<ChainResult> Manage(ChainPlan p){Managed++;Plans.Add(p);Pending=new();return Pending.Task;}
        public void CancelWhere(Func<string,bool> p){Cancelled++;Pending?.TrySetResult(new(false));}
    }
    private sealed class Pandora : IPandorasBoxIpc
    {
        public bool Enabled=true;
        public bool IsAvailable=>true;
        public bool? GetFeatureEnabledInternal(string n)=>Enabled;
        public void SetFeatureEnabledInternal(string n,bool v)=>Enabled=v;
    }
    private sealed class Logger : ILogger<PandoraAutoOpenHold>{public void Info(string m){}}
    private sealed class Support : ISupportJobFactory {public bool TryGetCurrent(out SupportJob j){j=new(0);return false;}}
    private sealed class Game : ICarrotGameActions
    {
        public int CountValue=5,Uses,Interacts;
        public bool Ready {get;set;}=true;
        public bool ItemCastStarted {get;set;}
        public bool Dismounting;
        public Action<IGameObject>? OnInteract;
        public int Count(uint id)=>CountValue;
        public bool Has(uint id)=>CountValue>0;
        public bool TryDismount(ICondition c)=>Dismounting;
        public bool TryUse(uint id,string key,int ms,IPluginLog log,string prefix){Uses++;return true;}
        public void Interact(IGameObject o){Interacts++;OnInteract?.Invoke(o);}
    }
    private sealed class Rig
    {
        public Config Config=new();
        public Player Player=new(){Position=new(-258,3.5f,53)};
        public Tracker Tracker=new();
        public Nav Nav=new();
        public Zone Zone=new();
        public Game Game=new();
        public Mode Mode=new();
        public Manager Manager=new();
        public Pandora Pandora=new();
        public HashSet<ConditionFlag> Flags=[];
        public List<IGameObject> Objects=[];
        public Core Core;
        public Rig()
        {
            Config.TreasureConfig.ReturnToBaseCampAfterHunt=false;
            var condition=Mock<ICondition>((m,a)=>m.Name=="get_Item" && a?.Length==1
                ? Flags.Contains((ConditionFlag)a[0]!) : m.ReturnType.IsValueType ? Activator.CreateInstance(m.ReturnType):null);
            var objects=Mock<IObjectTable>((m,a)=>m.Name switch
            {
                "get_LocalPlayer"=>Player.PlayerCharacter,
                "GetEnumerator"=>((IEnumerable<IGameObject>)Objects).GetEnumerator(),
                "get_Length" or "get_Count"=>Objects.Count,
                _=>m.ReturnType.IsValueType ? Activator.CreateInstance(m.ReturnType):null
            });
            Zone.Pads=[new(1,new(-259,3.5f,53),40)];
            var config=new TreasureConfig(Config);
            var ninja=new NinjaHideAssist(Player,condition,new Support(),Mock<IPluginLog>());
            Core=new(Tracker,config,new UIConfig(),new MovementConfig(Config),Player,condition,objects,
                Nav,Nav,Zone,Mode,new LegacyChains(),Manager,Nav,Mock<IGameGui>(),Mock<IChatGui>(),Mock<IPluginLog>(),
                new LegacyTranslator(),new PandoraAutoOpenHold(Pandora,new Logger()),ninja,
                new CarrotLocationSyncService(Zone.Pads),Game);
        }
        public Obj Live(ulong id,Vector3? position=null)
        {
            var obj=new Obj{Id=id,Base=BOCCHI.Modules.Carrots.Upstream43.OccultObjectType.Carrot,Position=position??Zone.Pads[0].Position};
            Tracker.Items.Add(new Carrot(obj.Object));return obj;
        }
    }
    private static void SafetyDeferral()
    {
        var r = new Rig();
        var danger = r.Zone.Pads[0].Position;
        r.Live(101);
        r.Core.Toggle(); r.Core.Pause(); r.Core.ResumeAfterEscape(danger);
        Check(r.Core.Running && !r.Core.Paused && r.Core.Phase == CarrotHuntPhase.Idle
            && !Get<HashSet<int>>(r.Core,"finishedAuthoredIds").Contains(1),
            "A dangerous pad must remain unfinished, even when it is the only pad.");
        Set(r.Core,"dangerUntil",Environment.TickCount64-1);
        r.Core.Update();
        Check(r.Core.Running && r.Core.Phase != CarrotHuntPhase.Idle
            && !Get<HashSet<int>>(r.Core,"finishedAuthoredIds").Contains(1),
            "An expired danger cooldown must re-enter the actual unfinished pad instead of ending the hunt.");
        r.Core.OnStop();

        var alternate = new Rig();
        alternate.Zone.Pads.Add(new(2,danger+new Vector3(220,0,0),40));
        alternate.Live(102);
        alternate.Core.Toggle(); alternate.Core.Pause(); alternate.Core.ResumeAfterEscape(danger);
        Check(Get<CarrotData>(alternate.Core,"currentAuthored").Id == 2
            && !Get<HashSet<int>>(alternate.Core,"finishedAuthoredIds").Contains(1),
            "After retreat the real core must choose an alternate pad without permanently skipping the danger pad.");
        alternate.Core.OnStop();
    }

    public static void Run()
    {
        Settings();
        SafetyDeferral();
        Cache();
        Wall();
        var rig=new Rig();var live=rig.Live(1);var second=rig.Live(2);
        rig.Core.Toggle();
        Check(rig.Core.Running && rig.Core.Phase==CarrotHuntPhase.Pathing && rig.Mode.Starts==1 && !rig.Pandora.Enabled,"actual upstream Toggle must initialize the route and hold Pandora auto-open.");
        var target=Get<ulong?>(rig.Core,"currentLiveCarrotId");
        rig.Core.Pause();
        Check(rig.Core.Running && rig.Core.Paused && Get<ulong?>(rig.Core,"currentLiveCarrotId")==target,"Pause must retain the same unfinished pad and live binding.");
        rig.Core.Resume();
        rig.Game.Dismounting=true;
        rig.Core.Update();
        Check(rig.Core.Phase==CarrotHuntPhase.Pathing,"The item phase must wait until dismount has finished.");
        rig.Game.Dismounting=false;rig.Core.Update();
        Check(rig.Core.Phase==CarrotHuntPhase.UsingItem,"A nearby live carrot must enter the item phase.");
        rig.Game.Ready=false;rig.Core.Update();
        Check(rig.Game.Uses==0,"Animation lock/jump/mount readiness must block the request.");
        rig.Game.Ready=true;rig.Core.Update();
        Check(rig.Game.Uses==1 && rig.Core.Phase==CarrotHuntPhase.UsingItem,"UseItem acceptance is not confirmed success.");
        rig.Player.Casting=true;rig.Game.ItemCastStarted=false;rig.Core.Update();
        Check(rig.Core.Phase==CarrotHuntPhase.UsingItem,"An unrelated cast must not confirm Fortune Carrot.");
        rig.Player.Casting=false;
        Set(rig.Core,"itemUseIssuedAt",DateTime.UtcNow-TimeSpan.FromSeconds(3));
        rig.Core.Update();rig.Core.Update();
        Check(rig.Game.Uses==2,"A rejected cast must retry after the confirmation deadline.");
        rig.Player.Casting=true;rig.Game.ItemCastStarted=true;rig.Core.Update();
        Check(rig.Core.Phase==CarrotHuntPhase.WaitingForBunny,"A confirmed Fortune Carrot cast must start the bunny wait.");
        rig.Player.Casting=false;
        Set(rig.Core,"waitingForBunnySince",DateTime.UtcNow-TimeSpan.FromSeconds(21));
        rig.Core.Update();
        Check(rig.Core.Phase==CarrotHuntPhase.UsingItem,"No bunny and an unconsumed item must return to item use.");
        rig.Core.Update();
        rig.Player.Casting=true;rig.Core.Update();rig.Player.Casting=false;
        rig.Game.CountValue--;
        var bunny=new Obj{Id=99,Base=BOCCHI.Modules.Carrots.Upstream43.OccultObjectType.BunnyChest,Position=rig.Zone.Pads[0].Position};
        rig.Objects.Add(bunny.Object);rig.Game.OnInteract=_=>bunny.Dead=true;
        rig.Core.Update();
        Check(rig.Core.Phase==CarrotHuntPhase.OpeningBunny,"The spawned bunny must enter its own interaction phase.");
        // Upstream throttles this native interaction; only one request is needed in this simulation.
        rig.Core.Update();
        Check(rig.Game.Interacts==1,"The engine must actually issue the bunny interaction.");
        live.Dead=true;rig.Core.Update();
        Check(rig.Core.Phase==CarrotHuntPhase.Pathing && Get<ulong?>(rig.Core,"currentLiveCarrotId")==2,
            "A second live carrot at the same pad must be collected before finishing that pad.");
        Check(Get<HashSet<ulong>>(rig.Core,"usedLiveCarrotIdsAtPad").Contains(1),"The first spawn must be recorded as consumed.");
        rig.Core.SuspendForDeath();
        rig.Player.Position=new(800,250,800);
        rig.Core.Update();
        Check(rig.Core.Running && !Get<bool>(rig.Core,"wasDown"),"Revival must replan from the new position while retaining the hunt.");
        rig.Core.OnStop();
        Check(!rig.Core.Running && rig.Pandora.Enabled && rig.Manager.Cancelled>0,"Stop must release Pandora and cancel carrot-owned travel.");

        var limited=new Rig();limited.Live(3);limited.Core.Toggle();limited.Core.Update();
        Set(limited.Core,"fortuneCarrotUseAttempts",3);
        limited.Core.Update();
        Check(Get<HashSet<int>>(limited.Core,"finishedAuthoredIds").Contains(1),"Three failed uses must skip the pad with bounded retries.");
        limited.Core.OnStop();

        var loop=new Rig();loop.Config.CarrotsConfig.RepeatCarrotHunt=true;loop.Live(4);loop.Core.Toggle();
        Get<HashSet<int>>(loop.Core,"finishedAuthoredIds").Add(1);
        Set(loop.Core,"Phase",CarrotHuntPhase.Idle);loop.Core.Update();
        Check(loop.Core.Running && Get<HashSet<int>>(loop.Core,"finishedAuthoredIds").Count==0,"Existing loop setting must restart a completed tour.");
        loop.Zone.Active=false;loop.Core.Update();
        Check(!loop.Core.Running && loop.Pandora.Enabled,"Leaving Occult Crescent must stop and release optional integrations.");

        Travel();
        var timer=new OutrunTimer();var now=DateTimeOffset.UtcNow;
        Check(!timer.Update(true,now) && !timer.Update(true,now+TimeSpan.FromSeconds(9))
            && timer.Update(true,now+TimeSpan.FromSeconds(10)) && !timer.Update(false,now+TimeSpan.FromSeconds(11)),
            "The original ten-second outrun grace must reset after combat.");
        Check(NorthHornData.Pads.Length==25 && NorthHornData.Aetherytes.Length==6,"The full engine must use the pinned authored data.");
        Console.WriteLine("Carrot43: actual upstream phase machine, retry/confirmation, double-spawn, pause/resume, death/scene, travel, cleanup, loop and legacy settings passed.");
    }
    private static void Wall()
    {
        var r=new Rig();
        var pad=NorthHornData.Pads.Single(p=>p.Id==25);
        r.Zone.Pads.Clear();r.Zone.Pads.Add(pad);
        r.Player.Position=new(-929,160,721); // Reported wall collision at map 2.9,35.9.
        r.Flags.Add(ConditionFlag.Mounted);
        r.Live(25,new Vector3(-954,157.8f,706)); // Loaded live object on the far side.
        r.Core.Toggle();r.Core.Update();
        Check(Get<int>(r.Core,"walkViaIndex")==1 && r.Nav.Target==new Vector3(-899,157.8f,671)
            && r.Nav.Radius<1.5f && r.Game.Uses==0,
            "A loaded live carrot must not bypass the measured wall opening, whose path radius must be tighter than its arrival gate.");
        r.Player.Position=r.Nav.Target;r.Nav.Stop();r.Core.Update();
        Check(Get<int>(r.Core,"walkViaIndex")==2 && r.Nav.Target==new Vector3(-954,157.8f,706),
            "After reaching the opening, the same core must continue to the live carrot.");
        r.Core.OnStop();
    }
    private static void Cache()
    {
        var baked=NorthHornData.Pads.ToList();
        var wall=baked.Single(p=>p.Id==25);
        var actual=wall.Position+new Vector3(2,0,-14);
        var remote=new[]{new AcceptedCarrotLocation(1,1346,actual)};
        var merged=CarrotPadCatalog.Merge(baked,remote);
        Check(merged.Count==25 && merged.Single(p=>p.Id==25).Position==actual,
            "A real wall-side observation must correct the existing pad instead of adding a duplicate visit.");
        var far=new Vector3(1300,160,1300);
        merged=CarrotPadCatalog.Merge(baked,new[]{new AcceptedCarrotLocation(2,1346,far)});
        Check(merged.Count==26 && merged.Any(p=>p.Position==far),"A genuinely new runtime pad must remain available.");
        Check(CarrotPadCatalog.Merge(baked,new[]{new AcceptedCarrotLocation(3,1346,new(0,-500,0))}).Count==25,
            "Unloaded scene coordinates must never become search destinations.");
    }
    private static void Travel()
    {
        var r=new Rig();r.Live(7);r.Core.Toggle();
        var destination=new AethernetData{Id=5573,Position=new(-500,60,600),Destination=new(-502,60,602)};
        Set(r.Core,"hopDeparture",r.Zone.Main);Set(r.Core,"hopArrival",destination);
        Set(r.Core,"Phase",CarrotHuntPhase.ApproachingAetheryte);
        r.Flags.Add(ConditionFlag.Mounted);
        r.Core.Update();
        Check(r.Nav.Requests>0,"Approaching aethernet must issue an actual navigation request.");
        r.Player.Position=r.Zone.Main.Position;r.Nav.Moving=false;r.Core.Update();
        Check(r.Core.Phase==CarrotHuntPhase.Teleporting,"Arrival at the departure must advance to teleporting.");
        r.Core.Update();
        Check(r.Manager.Managed==1 && r.Manager.Plans[0].Destination==5573,"Teleport must queue the selected destination once.");
        r.Core.Update();Check(r.Manager.Managed==1,"An in-flight teleport must not be resubmitted.");
        r.Manager.Pending!.SetResult(new(true));r.Core.Update();
        Check(r.Core.Phase==CarrotHuntPhase.Pathing,"A successful hop must continue the carrot route.");
        Set(r.Core,"Phase",CarrotHuntPhase.Returning);r.Core.Update();
        Check(r.Manager.Plans[^1].ReturnToCamp,"Return phase must issue the real host return recipe.");
        r.Zone.Camp=true;r.Manager.Pending!.SetResult(new(true));r.Core.Update();
        Check(r.Core.Phase==CarrotHuntPhase.Pathing,"A verified camp return must continue the same hunt.");
        r.Core.OnStop();
    }
    private static void Settings()
    {
        var config=new Config { CompactMainWindow=true, ShowAdvancedUi=true };
        config.MountConfig.Mount=123;config.MountConfig.MountRoulette=false;
        config.CarrotsConfig.Enabled=true;config.CarrotsConfig.EnableCarrotHunt=true;
        config.CarrotsConfig.RepeatCarrotHunt=true;config.CarrotsConfig.ScoutWithoutCarrots=true;
        config.TreasureConfig.NinjaGearsetNumber=42;config.TreasureConfig.UseNinjaHideOnDangerousRoutes=true;
        config.TreasureConfig.UseOccultSprintWhileHidden=true;config.TreasureConfig.KnowledgeHideOffset=3;
        config.TreasureConfig.KnowledgeThreatEnterDistance=17f;config.TreasureConfig.KnowledgeThreatExitDistance=31f;
        config.AutomatorConfig.MinimumInstancePopulation=37;
        var settings=new JsonSerializerSettings { TypeNameHandling=TypeNameHandling.Objects };
        var json=JsonConvert.SerializeObject(config,settings);
        var restored=JsonConvert.DeserializeObject<Config>(json,settings)!;
        Check(!restored.Migrate(),"A current persisted config must not be remigrated.");
        Check(JToken.DeepEquals(JToken.Parse(json),JToken.Parse(JsonConvert.SerializeObject(restored,settings))),
            "Persisted values of every serialized config subtree must survive unchanged.");
        var view=new TreasureConfig(restored);var movement=new MovementConfig(restored);
        Check(restored.GetType().Assembly.GetName().Name=="BOCCHI"
            && view.LoopCarrotHunt && view.CarrotHuntScoutWithoutItem && view.UseNinjaHideOnDangerousRoutes
            && view.UseOccultSprintWhileHidden && view.NinjaGearsetNumber==42 && view.KnowledgeHideOffset==3
            && view.KnowledgeThreatEnterDistance==17f && view.KnowledgeThreatExitDistance==31f
            && movement.PreferredMountId==123,"Live host adapters must use the original persisted switches, gearset and mount.");
        restored.CarrotsConfig.RepeatCarrotHunt=false;restored.MountConfig.MountRoulette=true;
        Check(!view.LoopCarrotHunt && movement.PreferredMountId==0,"Setting changes must apply live without creating a second config.");
    }
}
