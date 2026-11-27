using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using BOCCHI;
using BOCCHI.Modules.Carrots;
using BOCCHI.Pathfinding;

public static class CarrotPortChecks
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var points = NorthHornCarrotRoute.Merge([]);
        Check(points.Count == 25, "A fresh North Horn install must have all 25 authored base pads.");
        // Independent data fixture copied verbatim from upstream tag 4.3.0.0, AGPL-3.0-or-later.
        var upstream = JObject.Parse(File.ReadAllText("tests/BOCCHI.DataSmoke/Fixtures/north-horn-carrots-4.3.0.0.json"));
        Check((uint)upstream["territoryId"]! == 1346, "The reference fixture must describe North Horn.");
        var upstreamPoints = ((JArray)upstream["carrots"]!).Select(c =>
            new Vector3((float)c["x"]!, (float)c["y"]!, (float)c["z"]!)).ToArray();
        Check(upstreamPoints.Length == points.Count && upstreamPoints.All(p => points.Values.Contains(p)),
            "All 25 shipped positions must match the independently pinned upstream release data.");
        var stale = new Vector3(-581f, 160f, 791f);
        var corrected = new Vector3(-580.706f, 160.923f, 794.941f);
        var extra = new Vector3(1300f, 10f, 1200f);
        var merged = NorthHornCarrotRoute.Merge(new[]
        {
            new System.Collections.Generic.KeyValuePair<uint, Vector3>(RuntimeNodeId.FromPosition(stale), stale),
            new System.Collections.Generic.KeyValuePair<uint, Vector3>(RuntimeNodeId.FromPosition(extra), extra),
        });
        Check(merged.Count == 26 && merged.ContainsValue(corrected) &&
              !merged.ContainsKey(RuntimeNodeId.FromPosition(stale)) && merged.ContainsValue(extra),
            "Old displaced cache pads must merge into the corrected pad without losing extra observations.");
        var ordered = NorthHornCarrotRoute.Order(new Vector3(900, 0, -900), points.Keys, points);
        Check(ordered.Count == 25 && ordered.Distinct().Count() == 25, "Every requested pad must occur exactly once.");
        var regions = ordered.Select(id => NorthHornCarrotRoute.Region(points[id])).ToArray();
        Check(regions.SequenceEqual(regions.Order()), "North Horn must finish middle, west, NW, NE in that order.");
        var remaining = ordered.Skip(8).ToArray();
        Check(NorthHornCarrotRoute.Order(Vector3.Zero, remaining, points).ToHashSet().SetEquals(remaining),
            "Resume/replanning must use exactly the unfinished pads.");
        Check(NorthHornCarrotRoute.TryApproachVia(
                  RuntimeNodeId.FromPosition(new Vector3(-956.1f,157.8f,720.2f)), out var via) &&
              via == new Vector3(-904f,157.8f,636f), "The west-ridge wind pad needs the authored safe approach.");
        var wallNode = RuntimeNodeId.FromPosition(new Vector3(-956.1f,157.8f,720.2f));
        Check(NorthHornCarrotRoute.TryApproachVia(wallNode,1,out var opening)
              && MathF.Abs(0.02f * opening.X + 21.48f - 3.5f) < 0.0001f
              && MathF.Abs(0.02f * opening.Z + 21.48f - 34.9f) < 0.0001f,
            "The required wall opening must convert back to the user-confirmed map (3.5,34.9).");
        Check(!NorthHornCarrotRoute.TryApproachVia(wallNode,2,out _)
              && !NorthHornCarrotRoute.TryApproachVia(wallNode,-1,out _),
            "The wall approach must finish after exactly the wind landing and opening.");
        Check(points.Keys.Where(id=>id!=wallNode).All(id=>!NorthHornCarrotRoute.TryApproachVia(id,1,out _)),
            "Other North Horn carrots must not inherit this wall detour.");
        var wallStall = new Vector3(-929f,160f,721f); // map (2.9,35.9)
        Check(NorthHornCarrotRoute.InitialApproachIndex(wallNode,wallStall)==1,
            "A player already stuck on the ridge must approach the opening without walking back to the wind landing.");
        Check(NorthHornCarrotRoute.InitialApproachIndex(wallNode,opening-new Vector3(0,30f,0))==0,
            "A player on a lower floor must not skip the original wind approach.");
        Check(!NorthHornCarrotRoute.HasReachedApproach(wallStall,opening,1)
              && !NorthHornCarrotRoute.HasReachedApproach(opening+new Vector3(2,0,0),opening,1)
              && !NorthHornCarrotRoute.HasReachedApproach(opening+new Vector3(0,10,0),opening,1)
              && NorthHornCarrotRoute.HasReachedApproach(opening,opening,1),
            "The opening must be physically reached on the right floor; a nearby wall or another floor does not count.");
        var reportedPad = new Vector3(-954f,157.8f,706f); // map (2.4,35.6)
        var reportedId = RuntimeNodeId.FromPosition(reportedPad);
        Check(NorthHornCarrotRoute.TryApproachVia(reportedId,reportedPad,1,out var observedOpening)
              && observedOpening==opening,
            "A live/runtime pad at the reported carrot position must use the same entrance even when its ID differs from the authored pad.");
        Check(NorthHornCarrotRoute.InitialApproachIndex(reportedId,reportedPad,wallStall)==1
              && NorthHornCarrotRoute.InitialApproachIndex(reportedId,reportedPad,reportedPad)==2,
            "The outside stall must detour, while a player already beside this carrot must not leave and re-enter.");
        Check(!NorthHornCarrotRoute.TryApproachVia(123,new Vector3(-954f,100f,706f),1,out _)
              && !NorthHornCarrotRoute.TryApproachVia(123,new Vector3(-850f,157.8f,706f),1,out _),
            "The runtime exception must stay on the reported floor and within this small enclosure.");
        var nudge = NorthHornCarrotRoute.LateralNudge(Vector3.Zero, new Vector3(10,0,0));
        Check(MathF.Abs(nudge.Length() - 3f) < 0.001f && MathF.Abs(nudge.X) < 0.001f,
            "A recovery nudge must move sideways rather than farther into the obstacle.");

        var watch = new CarrotWalkStuckWatch(new(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(18), 2));
        var clock = new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
        Check(watch.Tick(1,100,clock) == CarrotWalkStuckWatch.Action.None, "New nodes need a fresh progress clock.");
        foreach (var cycle in new[] { 0, 18, 36 })
        {
            Check(watch.Tick(1,100,clock.AddSeconds(cycle+10)) == CarrotWalkStuckWatch.Action.Nudge,
                "A stalled node must first attempt a lateral recovery.");
            var expected = cycle == 36 ? CarrotWalkStuckWatch.Action.GiveUp : CarrotWalkStuckWatch.Action.Repath;
            Check(watch.Tick(1,100,clock.AddSeconds(cycle+18)) == expected,
                "Repeated stalls must end in skipping the node, not an endless navigation loop.");
        }
        watch.Reset();
        watch.Tick(1,100,clock);
        Check(watch.Tick(1,100,clock.AddSeconds(10)) == CarrotWalkStuckWatch.Action.Nudge,
            "Set up a pending nudge before a slow navigation cancellation.");
        watch.DelayBy(TimeSpan.FromSeconds(15));
        Check(watch.Tick(1,100,clock.AddSeconds(32)) == CarrotWalkStuckWatch.Action.None &&
              watch.Tick(1,100,clock.AddSeconds(33)) == CarrotWalkStuckWatch.Action.Repath,
            "Waiting for old navigation to drain must preserve the recovery stage and its finite escalation budget.");
        watch.Reset();
        watch.Tick(1,100,clock);
        watch.Tick(1,80,clock.AddSeconds(9));
        Check(watch.Tick(1,80,clock.AddSeconds(10)) == CarrotWalkStuckWatch.Action.None,
            "Real progress must not be treated as a stuck route.");
        Check(watch.Tick(2,200,clock.AddMinutes(10)) == CarrotWalkStuckWatch.Action.None,
            "A newly selected pad must not inherit the previous pad's timeout.");
        watch.RestartProgress(clock.AddMinutes(20));
        Check(watch.Tick(2,300,clock.AddMinutes(20)) == CarrotWalkStuckWatch.Action.None,
            "A legitimate teleport must restart distance measurement from the new floor/position.");

        var budget = new CarrotJumpBudget();
        for (int i=0;i<5;i++) Check(budget.Next(Vector3.Zero,i*1000) == CarrotJumpBudget.Decision.Jump,
            "The bounded recovery may try five jumps at one obstruction.");
        Check(budget.Next(Vector3.Zero,5000) == CarrotJumpBudget.Decision.Stop &&
              budget.Next(Vector3.Zero,6000) == CarrotJumpBudget.Decision.Wait,
            "The sixth attempt must stop navigation and avoid repeatedly forcing the same jump.");
        Check(budget.Next(new Vector3(10,0,0),7000) == CarrotJumpBudget.Decision.Jump,
            "Moving away from the obstruction must release the local jump cooldown.");
        budget.Reset();
        Check(budget.Next(Vector3.Zero,8000) == CarrotJumpBudget.Decision.Jump,
            "The next pad must start with a fresh jump budget.");

        var backupRoot = Path.Combine(Path.GetTempPath(), "bocchi-backup-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(backupRoot,"BOCCHI","runtime-hunt-nodes"));
        try
        {
            var source = Path.Combine(backupRoot,"BOCCHI.json");
            var configDir = Path.Combine(backupRoot,"BOCCHI");
            File.WriteAllText(source, "{\"Version\":4,\"MountConfig\":{\"Mount\":400}}");
            File.WriteAllText(Path.Combine(configDir,"runtime-hunt-nodes","carrot-1346.json"), "{\"SchemaVersion\":1}");
            var original = File.ReadAllText(source);
            CarrotUpgradeBackup.Ensure(source,configDir);
            var backup = Path.Combine(configDir,"backups","wayne-carrot-3.6.3.1","BOCCHI.json");
            Check(File.ReadAllText(backup) == original && File.ReadAllText(source) == original,
                "The upgrade backup must be byte-preserving and must not rewrite current settings.");
            File.WriteAllText(source, "{\"Version\":4,\"MountConfig\":{\"Mount\":1}}");
            CarrotUpgradeBackup.Ensure(source,configDir);
            Check(File.ReadAllText(backup) == original, "Later reloads must never overwrite the first pre-upgrade backup.");
            var blocker = Path.Combine(backupRoot, "not-a-directory");
            File.WriteAllText(blocker, "blocked");
            Exception? reported = null;
            Check(!CarrotUpgradeBackup.TryEnsure(source,blocker,exception => reported=exception)
                  && reported is IOException && (int)JObject.Parse(File.ReadAllText(source))["MountConfig"]!["Mount"]! == 1,
                "A backup write failure must be reported without throwing or rewriting the current settings.");
        }
        finally
        {
            var absolute = Path.GetFullPath(backupRoot);
            Check(absolute.StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase) &&
                  Path.GetFileName(absolute).StartsWith("bocchi-backup-check-",StringComparison.Ordinal),
                "Test cleanup must stay within its own temporary folder.");
            Directory.Delete(absolute,true);
        }

        var compatibilityFile = Environment.GetEnvironmentVariable("BOCCHI_COMPAT_INPUT");
        if (!string.IsNullOrEmpty(compatibilityFile))
        {
            var text = File.ReadAllText(compatibilityFile);
            var config = JsonConvert.DeserializeObject<Config>(text, new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.Auto });
            Check(config != null, "Existing user configuration must deserialize.");
            var count = CheckSavedValues(JObject.Parse(text), config!, "config");
            Check(count > 50, "The actual saved configuration must include meaningful preference coverage.");
            Console.WriteLine($"Preserved {count} writable saved configuration values from the existing BOCCHI settings.");
        }
        Console.WriteLine("Carrot port: authored pads, cache correction, region order, resume, bounded recovery, jumps and backup checks passed.");
    }

    private static int CheckSavedValues(JToken saved, object? actual, string path)
    {
        if (saved.Type == JTokenType.Null) { Check(actual == null, path + " must remain null."); return 1; }
        Check(actual != null, path + " lost its saved value.");
        if (saved is JObject metadata && metadata["$values"] is JArray values) saved = values;
        if (saved is JArray array)
        {
            var items = ((IEnumerable)actual!).Cast<object?>().ToArray();
            Check(array.Count == items.Length,path + " changed its saved collection size.");
            int count=0; for(int i=0;i<array.Count;i++) count+=CheckSavedValues(array[i],items[i],path+"["+i+"]");
            return count;
        }
        if (saved is JObject obj)
        {
            int count=0;
            foreach (var property in obj.Properties())
            {
                if (property.Name.StartsWith("$",StringComparison.Ordinal)) continue;
                if (actual is IDictionary dictionary)
                {
                    var keyType = actual.GetType().GetGenericArguments()[0];
                    object key = keyType == typeof(string) ? property.Name :
                        keyType.IsEnum ? Enum.Parse(keyType,property.Name) : Convert.ChangeType(property.Name,keyType);
                    Check(dictionary.Contains(key),path+" lost a saved dictionary entry.");
                    count+=CheckSavedValues(property.Value,dictionary[key],path+"."+property.Name);
                    continue;
                }
                var info = actual!.GetType().GetProperty(property.Name,BindingFlags.Instance|BindingFlags.Public);
                if (info?.SetMethod != null)
                    count+=CheckSavedValues(property.Value,info.GetValue(actual),path+"."+property.Name);
                else
                {
                    var field = actual.GetType().GetField(property.Name,BindingFlags.Instance|BindingFlags.Public);
                    if (field != null && !field.IsInitOnly)
                        count+=CheckSavedValues(property.Value,field.GetValue(actual),path+"."+property.Name);
                }
            }
            return count;
        }
        var expectedToken = (JValue)saved;
        var actualToken = JToken.FromObject(actual!);
        if (saved.Type is JTokenType.Integer or JTokenType.Float)
        {
            var expected=Convert.ToDouble(expectedToken.Value);
            var value=Convert.ToDouble(((JValue)actualToken).Value);
            Check(Math.Abs(value-expected) <= 0.0001*Math.Max(1,Math.Abs(expected)),path+" changed a saved number.");
        }
        else Check(JToken.DeepEquals(saved,actualToken),path+" changed a saved value.");
        return 1;
    }
}
