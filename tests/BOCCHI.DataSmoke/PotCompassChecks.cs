using System.Numerics;
using BOCCHI.Modules.Automator.Pots;
using static BOCCHI.Modules.Automator.Pots.PotTreasureFilter;
using D = BOCCHI.Modules.Automator.Pots.PotHintDirection;
using R = BOCCHI.Modules.Automator.Pots.PotHintDistance;

static class PotCompassChecks
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool value, string label)
        {
            if (!value) throw new InvalidOperationException($"Compass: {label}");
            checks++;
        }
        var time = TimeSpan.FromMinutes(6);
        var pads = PotZoneData.GetPrimaryPads(2073).ToList();
        var a = new Vector3(-259.6f, 3.68f, 56.9f);
        var b = new Vector3(-512, 42, -389);
        var c = new Vector3(-109.545f, 8.048f, -210.186f);
        var old = Narrow(pads, a, D.West, R.Immediate, OctantTolerance);
        if (old.Count == 0) old = Narrow(pads, a, D.West, R.Immediate, WideTolerance);
        Check(old.Count > 0 && Distance2D(old[0], a) > 500, "previous distant pad");
        var compass = new PotCompass();
        Vector3? Mesh(Vector3 probe) => probe;
        var next = compass.Select(pads, pads, a, D.West, R.Immediate, true, time, Mesh);
        Check(compass.LocalProbe && next.Count == 1 && next[0].X < a.X && Distance2D(a,next[0]) <= 20, "local west");
        Check(compass.Visited(a) && !compass.Visited(a + Vector3.UnitY * 15), "floor");
        Check(!new PotCompass().Visited(a), "second chance independent");
        Check(!new PotCompass().Select(pads, pads, a, D.West, R.Immediate, true, time, _ => null).Any(), "failed projection");
        Check(!new PotCompass().Select(pads, pads, a, D.West, R.Immediate, true, time, p => p + Vector3.UnitY*10).Any(), "unsafe projection");
        var pool = new List<Vector3> { a,b,c,Vector3.Zero };
        var second = compass.Select(pool, pool, b, D.SouthEast, R.BeyondFar, true, time, Mesh);
        Check(!second.Contains(a) && !second.Contains(b), "AB");
        var third = compass.Select(pool, [a], c, D.SouthWest, R.BeyondFar, true, time, Mesh);
        Check(third.SequenceEqual([Vector3.Zero]) && compass.Recovered, "ABC");
        var denied = new PotCompass();
        denied.Select(pool,pool,a,D.West,R.Immediate,false,time,Mesh);
        Check(!denied.Visited(a), "unconfirmed item");
        var near = new Vector3(110,0,0);
        var far = new Vector3(170,0,0);
        var priority = new PotCompass();
        priority.Select([near,far],[],new(170,0,30),D.North,R.Close,true,time,Mesh);
        Check(priority.Select([near,far],[],Vector3.Zero,D.East,R.Far,true,time,Mesh)[0]==far, "previous bearing");
        Check(priority.Select([near,far],[],Vector3.Zero,D.East,R.Far,true,TimeSpan.FromSeconds(80),Mesh)[0]==near, "deadline");
        var north = PotZoneData.GetPrimaryPads(2072).ToList();
        var observed = new PotCompass();
        var from = new Vector3(-251.781f,66.083f,-864.383f);
        var good = observed.Select(north,north,from,D.North,R.Immediate,true,time,Mesh);
        Check(!observed.LocalProbe && good.Count > 0 && Distance2D(from,good[0]) < 20, "known close spot");

        // Approximate first-coffer destinations inferred from successful North Horn route requests.
        // The client may stop short, so project the request onto the nearest authored pad.
        (uint id, float x, float z)[] successful =
        [
            (2073,71,942), (2072,-596,-285), (2073,-270,876), (2072,440,-927),
            (2073,71,942), (2072,939,-273), (2073,28,-17), (2072,-252,-880),
            (2072,939,-273), (2073,-185,668), (2072,-456,-366)
        ];
        int matched = 0;
        foreach (var sample in successful)
        {
            var goal = new Vector3(sample.x,0,sample.z);
            var poolForFate = PotZoneData.GetPrimaryPads(sample.id).ToList();
            var actual = poolForFate.MinBy(p => Distance2D(p,goal));
            if (Distance2D(actual,goal) > 10) continue;
            var location = PotZoneData.PotFates.First(f => f.Id == sample.id).Center;
            var replay = new PotCompass();
            var options = poolForFate;
            for (int i=0; i<10 && Distance2D(location,actual)>2; i++)
            {
                float d = Distance2D(location,actual);
                var dir = (D)(1+(int)((Bearing(location,actual)+22.5f)/45f)%8);
                var bucket = d<=20 ? R.Immediate : d<=100 ? R.Close : d<=200 ? R.Far : R.BeyondFar;
                options = replay.Select(poolForFate,options,location,dir,bucket,true,time,Mesh);
                if (options.Count==0) break;
                location = options[0];
            }
            Check(Distance2D(location,actual)<=2,"inferred destination");
            matched++;
        }
        Console.WriteLine($"Compass: {matched}/{successful.Length} historical route endpoints matched and simulated.");

        int cases=0, solved=0, previous=0, lost=0;
        foreach (var fate in PotZoneData.PotFates)
        {
            var locations = PotZoneData.GetPrimaryPads(fate.Id).ToList();
            foreach (var target in locations)
            {
                bool Simulate(bool original)
                {
                    var memory = new PotCompass();
                    var point = fate.Center;
                    var basis = locations;
                    for (int i=0; i<=10; i++)
                    {
                        float distance = Distance2D(point,target);
                        if (distance <= 2f) return true;
                        if (i==10) break;
                        D dir = (D)(1 + (int)((Bearing(point,target)+22.5f)/45f)%8);
                        R range = distance <= 20 ? R.Immediate : distance <= 100 ? R.Close : distance <= 200 ? R.Far : R.BeyondFar;
                        if (original)
                        {
                            basis = Narrow(basis,point,dir,range,OctantTolerance);
                            if (basis.Count==0) basis = Narrow(locations,point,dir,range,OctantTolerance);
                            if (basis.Count==0) basis = Narrow(locations,point,dir,range,WideTolerance);
                        }
                        else
                        {
                            basis = memory.Select(locations,basis,point,dir,range,true,time,Mesh);
                            Check(!basis.Any(memory.Visited), "revisited");
                        }
                        if (basis.Count==0) return false;
                        point=basis[0];
                    }
                    return false;
                }
                bool before=Simulate(true), after=Simulate(false);
                if (before) previous++;
                if (after) solved++;
                if (before && !after) lost++;
                cases++;
            }
        }
        Console.WriteLine($"Compass: {checks} checks. Synthetic exact hints on {cases} pads: {previous} -> {solved}, lost {lost}.");
        Check(lost==0 && solved==cases,"known destinations");
    }
}
