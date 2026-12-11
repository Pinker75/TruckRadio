using TruckRadio.Application;
using TruckRadio.Domain;

static class AutoSelectionChecks
{
    static RadioMap Map(double otherX=4500,int localCount=1)=>new("ets2:profile:dlc",
        [new("ca","local","a",0,0),new("cb","other","b",otherX,0)],[new("a"),new("b")],
        Enumerable.Range(1,localCount).Select(i=>new RadioCandidate("a"+i,"a")).Append(new("b1","b")));
    static void Favorites(Harness h,params string[] ids)=>h.Send(new SetFavorites(
        ids.GroupBy(id=>id[..1]).ToDictionary(g=>g.Key,g=>g.First()),ids.ToHashSet()));
    public static void Run(Action<string,Action> check)
    {
        check("selection-55-to-65-needs-three-continuous-seconds",()=>{
            var map=new RadioMap("ets2:profile:dlc",
                [new("a","a","a",-7500*Math.Sqrt(.60),0),new("b","b","b",7500*Math.Sqrt(.50),0)],
                [new("a"),new("b")],[new("a1","a"),new("b1","b")]);
            var h=new Harness(map);
            h.Send(new SelectManual("a1"));h.Playing();h.Frame(-100);h.Send(new SetAuto());
            for(int i=0;i<8;i++)h.Frame(0);
            h.Frame(-100); // The lead drops under 10 points and resets the timer.
            long start=h.Now+250;
            for(int i=0;i<12;i++)h.Frame(0);
            Harness.Assert(h.State.StationId=="a1","no early switch after interrupted lead");
            h.Frame(0);
            Harness.Assert(h.State.StationId=="b1"&&h.Plays.Last().AtMilliseconds==start+3000,"exact 55 to 65 switches after three seconds");
        });
        check("selection-85-or-96-to-100-keeps-clean-station",()=>{
            foreach(double signal in new[]{.85,.96}) {
                var map=new RadioMap("ets2:profile:dlc",
                    [new("a","a","a",-7500*Math.Sqrt(1.15-signal),0),new("b","b","b",0,0)],
                    [new("a"),new("b")],[new("a1","a"),new("b1","b")]);
                var h=new Harness(map);h.Send(new SelectManual("a1"));h.Playing();h.Frame(0);h.Send(new SetAuto());
                for(int i=0;i<20;i++)h.Frame(0);
                Harness.Assert(h.State.StationId=="a1"&&h.Plays.Count==1,"clean signal keeps the selected program");
                h.Fail();
                Harness.Assert(h.State.StationId=="b1"&&h.Plays.Count==2,"failure can replace a clean station immediately");
            }
        });
        check("selection-single-station-never-needs-random",()=>{
            int calls=0;var map=new RadioMap("ets2:profile:dlc",[new("c","town","a",0,0)],[new("a")],[new("a1","a")]);
            var h=new Harness(map,n=>{calls++;return n-1;});h.Auto();h.Frame(0);
            Harness.Assert(h.State.StationId=="a1"&&calls==0,"sole available station selected directly");
        });
        check("favorite-start-threshold-and-return-after-five-unbroken-seconds",()=>{
            double edge = 7500*Math.Sqrt(1.15-.60);
            var map=Map(edge);
            var h=new Harness(map);Favorites(h,"b1");h.Auto();h.Frame(0);
            Harness.Assert(h.State.StationId=="b1","favorite starts at exactly 60 percent");
            h=new Harness(map);Favorites(h,"b1");h.Auto();h.Frame(-2);h.Playing();
            Harness.Assert(h.State.StationId=="a1","below threshold uses ordinary strongest");
            for(int i=0;i<18;i++)h.Frame(0);
            h.Frame(-2);
            for(int i=0;i<20;i++)h.Frame(0);
            Harness.Assert(h.State.StationId=="a1","interrupted return must start timing again");
            h.Frame(0);
            Harness.Assert(h.State.StationId=="b1","return to 60 percent favorite while ordinary is at 100 percent");
        });
        check("favorite-hold-lead-dwell-and-loss",()=>{
            double edge=7500*Math.Sqrt(1.15-.60);
            double rival=7500*Math.Sqrt(1.15-.74);
            var map=new RadioMap("ets2:profile:dlc",[new("ca","a","a",-edge,0),new("cb","b","b",rival,0)],
                [new("a"),new("b")],[new("a1","a"),new("b1","b")]);
            var h=new Harness(map);Favorites(h,"a1");h.Auto();h.Frame(0);h.Playing();
            for(int i=0;i<23;i++)h.Frame(0);
            for(int i=0;i<23;i++)h.Frame(1);
            Harness.Assert(h.State.StationId=="a1","hold at threshold or with insufficient lead");
            for(int i=0;i<20;i++)h.Frame(500);
            Harness.Assert(h.State.StationId=="a1","no departure before five seconds");
            h.Frame(500);
            Harness.Assert(h.State.StationId=="b1","sustained lead replaces weak favorite");
            h=new Harness(map);Favorites(h,"a1");h.Auto();h.Frame(0);h.Playing();h.Frame(rival);
            Harness.Assert(h.State.StationId=="b1","lost favorite replaced immediately");
        });
        check("selection-clear-100-percent-is-a-real-tie-across-regions",()=>{
            int pool=0;var h=new Harness(Map(1000),n=>{pool=n;return n-1;});h.Auto();h.Frame(0);
            Harness.Assert(h.State.StationId=="b1"&&pool==2,"q differs but both have clean 100 percent signal");
            h.Playing();int count=h.Plays.Count;for(int i=0;i<100;i++)h.Frame(i%2==0?0:200);
            Harness.Assert(h.Plays.Count==count&&h.State.StationId=="b1","equal signal randomized again during healthy playback");
        });
        check("selection-equal-best-favorites-form-the-random-pool",()=>{
            int pool=0;var h=new Harness(Map(1000,2),n=>{pool=n;return n-1;});Favorites(h,"a1","a2");h.Auto();h.Frame(0);
            Harness.Assert(h.State.StationId=="a2"&&pool==2,"random pool included ordinary tied stations or lost a favorite");
            Favorites(h,"a1");h.Playing();int count=h.Plays.Count;h.Frame(0);
            Harness.Assert(h.Plays.Count==count&&h.State.StationId=="a2","star edit interrupted an equally strong station");
        });
        check("selection-random-tie-does-not-block-a-later-real-improvement",()=>{
            var h=new Harness(Map(2000),n=>n-1);h.Auto();h.Frame(0);h.Playing();
            Harness.Assert(h.State.StationId=="b1","tie fixture did not choose second region");
            for(int i=0;i<13;i++)h.Frame(-3000);
            Harness.Assert(h.State.StationId=="a1"&&h.Plays.Count==2,"remembered candidate region blocked a real signal improvement after random choice");
        });
        check("selection-strength-compares-before-display-rounding",()=>{
            var map=new RadioMap("ets2:profile:dlc",[new("ca","a","a",6200,0),new("cb","b","b",6207.5,0)],
                [new("a"),new("b")],[new("a1","a"),new("b1","b")]);
            var h=new Harness(map);Favorites(h,"b1");h.Auto();h.Frame(0);
            Harness.Assert(h.State.StationId=="a1","rounded equal percentages hid the truly stronger signal");
        });
        check("selection-recovery-ranks-remaining-signals-before-favorites",()=>{
            var h=new Harness(Map(6200,2));Favorites(h,"b1");h.Auto();h.Frame(0);h.Playing();h.Fail();
            Harness.Assert(h.State.StationId=="a2","recovery skipped remaining strongest nonfavorite");
            h.Fail();Harness.Assert(h.State.StationId=="b1","recovery failed to fall back to next best healthy candidate");
            h.Playing();int count=h.Plays.Count;for(int i=0;i<20;i++)h.Frame(0);
            Harness.Assert(h.Plays.Count==count&&h.State.StationId=="b1","steady frames repeatedly retried failed stronger streams");
        });
        check("selection-identical-stream-aliases-keep-best-reception",()=>{
            var source=Map();var map=new RadioMap(source.ProfileId,source.Cities,source.Regions,source.Stations,
                new Dictionary<string,string>{{"a1","shared"},{"b1","shared"}});
            var h=new Harness(map);Favorites(h,"b1");h.Auto();h.Frame(0);h.Fail();
            Harness.Assert(h.Plays.Count==1&&h.Plays[0].StationId=="a1"&&h.State.Playback==PlaybackState.WaitingForStations,"weak favored alias bypassed ranking or retried the same address");
        });
        check("selection-seeded-random-can-reach-every-equal-best-station",()=>{
            var random=new Random(20261110);var seen=new Dictionary<string,int>();
            for(int i=0;i<400;i++){var h=new Harness(Map(1000),random.Next);h.Auto();h.Frame(0);string id=h.State.StationId!;seen[id]=seen.GetValueOrDefault(id)+1;}
            Harness.Assert(seen.Count==2&&seen.Values.All(n=>n>100),"equal best pool is stuck on catalogue order");
        });
        check("selection-best-address-quarantine-cannot-be-bypassed",()=>{
            var h=new Harness(Map());h.Send(new SelectManual("a1"));h.Fail();h.Advance(1000);h.Fail();h.Advance(2000);h.Fail();
            h.Auto();h.Frame(0);Harness.Assert(h.State.StationId=="b1"&&h.Plays.Count(p=>p.StationId=="a1")==3,"selection ignored quarantine on stronger address");
        });
    }
}
