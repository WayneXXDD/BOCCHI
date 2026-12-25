using System.Reflection;
using BOCCHI;
using BOCCHI.Modules.Automator;
using BOCCHI.Modules.Carrots;
using BOCCHI.Modules.Pathfinder;
using BOCCHI.Modules.Teleporter;
using BOCCHI.Modules.Treasure;
using BOCCHI.Pathfinding;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Ocelot.Config.Attributes;
using Preference = BOCCHI.Pathfinding.NavigationPreference;

internal static class NavigationChoiceChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException($"Navigation choice: {message}");
    }

    public static void Run()
    {
        var absent = VnavmeshAvailabilityPolicy.Evaluate(false, false, null);
        var mtr = VnavmeshAvailabilityPolicy.Evaluate(true, true, new Version(2, 0, 0, 0));
        var vnav = VnavmeshAvailabilityPolicy.Evaluate(true, true, new Version(1, 2, 3, 15));
        var mtrOff = mtr with { Status = VnavmeshAvailabilityStatus.NotLoaded };
        var vnavOff = vnav with { Status = VnavmeshAvailabilityStatus.NotLoaded };

        foreach (var native in new[] { absent, mtrOff, mtr })
        foreach (var legacy in new[] { absent, vnavOff, vnav })
        foreach (var complete in new[] { false, true })
        {
            var usable = native == mtr && complete;
            var context = $"MTR={native.Status}, vnavmesh={legacy.Status}, endpoints={complete}";
            var expectedNative = new NavigationChoice(Preference.MappingTheRealm, native == absent ? absent : usable ? mtr : mtrOff);
            var expectedLegacy = new NavigationChoice(Preference.Vnavmesh, legacy);
            Check(NavigationChoice.Resolve(Preference.MappingTheRealm, native, legacy, complete) == expectedNative, $"Pinned MTR changed. {context}");
            Check(NavigationChoice.Resolve(Preference.Vnavmesh, native, legacy, complete) == expectedLegacy, $"Pinned vnavmesh changed. {context}");
            var automatic = NavigationChoice.Resolve(Preference.Auto, native, legacy, complete);
            if (usable || legacy == vnav)
                Check(automatic == (usable ? expectedNative : expectedLegacy), $"Wrong automatic provider. {context}");
            else
                Check(!automatic.Check.IsAvailable, $"Unavailable provider selected. {context}");
        }

        VerifySettings();
        VerifyDependencies<AutomatorConfig>(nameof(AutomatorConfig.Enabled), "Lifestream");
        VerifyDependencies<CarrotsConfig>(nameof(CarrotsConfig.EnableCarrotHunt), "Lifestream");
        VerifyDependencies<TreasureConfig>(nameof(TreasureConfig.EnableTreasureHunt), "Lifestream");
        VerifyDependencies<TeleporterConfig>(nameof(TeleporterConfig.PathToDestination));
        VerifyDependencies<TeleporterConfig>(nameof(TeleporterConfig.ApproachAetheryte));
        Console.WriteLine("54 navigation selection cases, legacy settings, three provider round-trips and five plugin gates passed.");
    }

    private static void VerifySettings()
    {
        var settings = new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.Objects };
        JObject Save(Config config) => JObject.Parse(JsonConvert.SerializeObject(config, settings));
        Config Load(JObject json) => JsonConvert.DeserializeObject<Config>(json.ToString(Formatting.None), settings)
            ?? throw new InvalidOperationException("Could not load synthetic navigation config.");
        const string key = nameof(PathfinderConfig.NavigationProvider);
        static JObject Paths(JObject root) => root[nameof(Config.PathfinderConfig)] as JObject
            ?? throw new InvalidOperationException("Missing pathfinder config.");

        var seed = new Config { CompactMainWindow = true };
        seed.PathfinderConfig.ReturnCost = 317f;
        seed.PathfinderConfig.CancelPathingOnManualCast = false;
        seed.AutomatorConfig.MinimumInstancePopulation = 42;
        seed.CarrotsConfig.EnableCarrotHunt = true;
        var old = Save(seed);
        Check(Paths(old).Remove(key), "Expected a serialized provider setting.");
        var upgraded = Load(old);
        Check(!upgraded.Migrate() && upgraded.PathfinderConfig.NavigationProvider == Preference.Auto,
            "A current config without a provider must default to Auto without rewriting other settings.");
        foreach (var provider in new[] { Preference.Auto, Preference.MappingTheRealm, Preference.Vnavmesh })
        {
            upgraded.PathfinderConfig.NavigationProvider = provider;
            var reopened = Load(Save(upgraded));
            Check(!reopened.Migrate() && reopened.PathfinderConfig.NavigationProvider == provider, $"Lost {provider} on reload.");
            var saved = Save(reopened);
            Check(Paths(saved).Remove(key) && JToken.DeepEquals(old, saved), $"Other settings changed after selecting {provider}.");
        }
    }

    private static void VerifyDependencies<T>(string name, params string[] expected)
    {
        var property = typeof(T).GetProperty(name) ?? throw new MissingMemberException(typeof(T).Name, name);
        var required = property.GetCustomAttribute<RequiredPluginAttribute>()?.dependencies ?? [];
        Check(required.SequenceEqual(expected), $"Incorrect requirements for {typeof(T).Name}.{name}.");
    }
}
