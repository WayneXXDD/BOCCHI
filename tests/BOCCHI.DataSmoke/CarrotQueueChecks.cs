using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BOCCHI.Modules.Carrots.Upstream43;
using Ocelot.Chain;

public static class CarrotQueueChecks
{
    private static readonly BindingFlags StaticFlags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static;
    private static readonly BindingFlags InstanceFlags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    private const string QueueId="BOCCHI##Carrot43";
    private static void Check(bool value,string message)
    {
        if(!value)throw new InvalidOperationException("Carrot queue: "+message);
    }
    public static void Run()
    {
        var svc=Assembly.Load("ECommons").GetType("ECommons.DalamudServices.Svc",true)!;
        var log=svc.GetProperty("Log",StaticFlags)!;
        var savedLog=log.GetValue(null);
        var registry=(IDictionary)typeof(ChainManager).GetField("queues",StaticFlags)!.GetValue(null)!;
        var saved=new List<DictionaryEntry>();
        foreach(DictionaryEntry entry in registry)saved.Add(entry);
        // Isolate this real queue-manager test from other smoke fixtures.
        registry.Clear();
        log.SetValue(null,AuditServiceProxy.Create(log.PropertyType,(method,args)=>AuditServiceProxy.Default(method.ReturnType)));
        try
        {
            var manager=new LegacyChainManager();
            var original=ChainManager.Get(QueueId);
            var created=typeof(ChainQueue).GetField("<createdAt>k__BackingField",InstanceFlags)
                ?? throw new MissingFieldException(typeof(ChainQueue).FullName,"createdAt");
            created.SetValue(original,DateTime.UtcNow-TimeSpan.FromSeconds(5));
            var frameworkType=typeof(ChainQueue).GetMethod("Tick")!.GetParameters()[0].ParameterType;
            var framework=AuditServiceProxy.Create(frameworkType,(method,args)=>AuditServiceProxy.Default(method.ReturnType));
            var tick=typeof(ChainManager).GetMethod("Tick",StaticFlags)!;
            tick.Invoke(null,new[]{framework});
            Check(!registry.Contains(QueueId),"The real Ocelot idle collector must remove the old empty queue.");

            var first=manager.Manage(new ChainPlan("CarrotHunt::Teleport(5575)").Then<AethernetTeleportChain,uint>(5575));
            Check(registry.Contains(QueueId),"Submitting after idle collection must reacquire a registered queue.");
            var current=(ChainQueue)registry[QueueId]!;
            Check(!ReferenceEquals(current,original) && current.QueueCount==1 && original.QueueCount==0
                && !first.IsCompleted,"The travel request must be in the live queue, never the detached queue.");
            var unrelated=ChainManager.Get("CarrotQueueChecks.Unrelated");
            manager.CancelWhere(name=>name.StartsWith("CarrotHunt",StringComparison.Ordinal));
            Check(first.IsCompletedSuccessfully && !first.Result.IsSuccess && current.QueueCount==0
                && registry.Contains("CarrotQueueChecks.Unrelated"),"Stop must cancel this request without removing another queue.");

            // GC happens again between travel legs. One manager must survive repeated collection.
            created.SetValue(current,DateTime.UtcNow-TimeSpan.FromSeconds(5));
            tick.Invoke(null,new[]{framework});
            Check(!registry.Contains(QueueId),"The just-completed queue must be eligible for idle collection again.");
            var second=manager.Manage(new ChainPlan("CarrotHunt::Return"){ReturnToCamp=true});
            var replacement=(ChainQueue)registry[QueueId]!;
            Check(!ReferenceEquals(replacement,current) && replacement.QueueCount==1 && current.QueueCount==0,
                "A later Return must also be submitted to the newly registered queue.");
            manager.CancelWhere(_=>true);
            Check(second.IsCompletedSuccessfully && !second.Result.IsSuccess && replacement.QueueCount==0,
                "Cancellation must reach the replacement queue.");
            unrelated.Dispose();
            Console.WriteLine("Carrot queue: real Ocelot idle collection, delayed Start, repeated travel/Return reacquisition and scoped cancellation passed.");
        }
        finally
        {
            foreach(ChainQueue queue in registry.Values)queue.Dispose();
            registry.Clear();
            foreach(var entry in saved)registry.Add(entry.Key,entry.Value);
            log.SetValue(null,savedLog);
        }
    }
}
