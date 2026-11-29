using TruckRadio.Application;
using TruckRadio.Domain;

static class AutoRecoveryChecks
{
    public static void Run(Action<string,Action> check)
    {
        check("auto-reaches-tenth-address-before-any-round-wait",()=> {
            var h=new Harness(Harness.Map(stations:10));h.Auto();h.Frame(0);
            for(int i=0;i<9;i++) {
                h.Fail();
                Harness.Assert(h.State.Playback==PlaybackState.Buffering&&h.State.RetryInMilliseconds is null,"untried address must start before any full-pass wait");
            }
            Harness.Assert(h.Plays.Count==10&&h.Plays.Select(p=>p.StationId).Distinct().Count()==10,"ten unique addresses must receive a chance");
            Harness.Assert(h.State.StationId=="a10","strongest equal-tier order must finish its untried addresses");
            h.Playing();Harness.Assert(h.State.Playback==PlaybackState.Playing,"tenth working stream must play");
        });
        check("auto-full-passes-wait-60-120-120-seconds",()=> {
            var h=new Harness(Harness.Map(stations:10));h.Auto();h.Frame(0);
            for(int i=0;i<10;i++)h.Fail();
            Harness.Assert(h.Plays.Count==10&&h.State.Playback==PlaybackState.WaitingForStations&&h.State.RetryInMilliseconds==60000&&h.State.PlayRequested,"all ten attempts then nonterminal waiting");
            long due=h.Now+60000;DriveTo(h,due-1);Harness.Assert(h.Plays.Count==10,"no early restart from frames");
            DriveTo(h,due);Harness.Assert(h.Plays.Count==11,"next pass starts without Play");
            for(int i=0;i<10;i++)h.Fail();
            Harness.Assert(h.State.RetryInMilliseconds==120000,"second round waits 120 seconds");
            DriveTo(h,h.Now+120000);for(int i=0;i<10;i++)h.Fail();
            Harness.Assert(h.State.RetryInMilliseconds==120000,"third round remains 120 seconds");
            DriveTo(h,h.Now+120000);for(int i=0;i<10;i++)h.Fail();
            Harness.Assert(h.State.RetryInMilliseconds==120000,"backoff remains capped at 120 seconds");
            for(int pass=0;pass<4;pass++)Harness.Assert(h.Plays.Skip(pass*10).Take(10).Select(p=>p.StationId).Distinct().Count()==10,"every pass covers all ten unique addresses");
        });
        check("auto-equal-tier-order-is-randomized-once-per-pass",()=> {
            int calls=0;
            var h=new Harness(Harness.Map(stations:10),n=>{calls++;return n-1;});h.Auto();h.Frame(0);
            int shuffled=calls;Harness.Assert(shuffled>0&&h.State.StationId=="a10","initial tie order must use the injected chooser");
            for(int i=0;i<9;i++)h.Fail();
            Harness.Assert(calls==shuffled&&h.Plays.Select(p=>p.StationId).Distinct().Count()==10,"failure must consume one fixed tie order without repeats or new draws");
        });
        check("auto-moving-recovery-ranks-remaining-signals-without-repeating-failed-addresses",()=> {
            var map=new RadioMap("ets2:profile:dlc",
                [new("ca","a","a",0,0),new("cb","b","b",4500,0),new("cc","c","c",7000,0)],
                [new("a"),new("b"),new("c")],[new("a1","a"),new("a2","a"),new("b1","b"),new("b2","b"),new("c1","c")]);
            var h=new Harness(map);h.Auto();h.Frame(0);h.Fail();h.Frame(1000);h.Fail();
            Harness.Assert(h.State.StationId=="b1","all strongest candidates precede weaker regions");
            h.Frame(2000);h.Fail();h.Frame(0);h.Fail();
            Harness.Assert(h.State.StationId=="c1"&&h.Plays.Select(p=>p.StationId).SequenceEqual(new[]{"a1","a2","b1","b2","c1"}),"movement must not restart stronger failed streams");
            h.Fail();long due=h.Now+60000;DriveTo(h,due-1);
            Harness.Assert(h.Plays.Count==5&&h.State.RetryInMilliseconds==1,"telemetry must not postpone the exhausted-pass deadline");
        });
        check("auto-unavailable-inflight-region-preserves-other-address-failures",()=> {
            var h=new Harness(Harness.Map(stations:3));h.Auto();h.Frame(0);h.Fail();long old=h.State.Generation;
            h.Frame(10000);Harness.Assert(h.State.StationId=="b1","departed region must cancel inflight selection");
            h.Send(new AudioFeedback(old,AudioFeedbackKind.Failed));h.Frame(0);
            Harness.Assert(h.State.StationId=="a3"&&h.Plays.Count(p=>p.StationId=="a1")==1&&h.Plays.Count(p=>p.StationId=="a2")==1,"returning to coverage must not repeat failed or cancelled addresses");
        });
        check("auto-newly-covered-address-can-start-before-full-pass-deadline",()=> {
            var map=new RadioMap("ets2:profile:dlc",[new("ca","a","a",0,0)],[new("a")],
                [new("a1","a"),new("a2","a",RelativeRadius:.1)]);
            var h=new Harness(map);h.Auto();h.Frame(2000);h.Fail();
            Harness.Assert(h.State.Playback==PlaybackState.WaitingForStations,"only first address initially covered");
            h.Frame(0);Harness.Assert(h.State.StationId=="a2"&&h.Plays.Count==2&&h.State.Playback==PlaybackState.Buffering,"newly available address must receive its first attempt immediately");
        });
        check("auto-protected-untried-address-resumes-same-pass-after-budget-wait",()=> {
            var map=new RadioMap("ets2:profile:dlc",[new("ca","a","a",0,0),new("cb","b","b",4500,0)],
                [new("a"),new("b")],[new("a1","a"),new("b1","b")]);
            var h=new Harness(map);h.Send(new SelectManual("a1"));h.Fail();h.Advance(1000);h.Fail();h.Advance(2000);h.Fail();
            h.Auto();h.Frame(0);Harness.Assert(h.State.StationId=="b1","protected stronger stream must be skipped");h.Fail();
            long due=h.Now+h.State.RetryInMilliseconds!.Value;DriveTo(h,due);
            Harness.Assert(h.State.StationId=="a1"&&h.Plays.Count(p=>p.StationId=="b1")==1,"budget wakeup must not repeat failed weaker streams: "+string.Join(",",h.Plays.Select(p=>$"{p.StationId}@{p.AtMilliseconds}"))+" state="+h.State);
        });
        check("auto-movement-reorders-untried-regions-by-current-signal",()=> {
            var map=new RadioMap("ets2:profile:dlc",
                [new("ca","a","a",0,0),new("cb","b","b",6500,0),new("cc","c","c",-4500,0)],
                [new("a"),new("b"),new("c")],[new("a1","a"),new("a2","a"),new("b1","b"),new("c1","c")]);
            var h=new Harness(map);h.Send(new SetFavorites(new Dictionary<string,string>{{"c","c1"}}));h.Auto();h.Frame(0);h.Fail();
            h.Frame(2000);h.Fail();
            Harness.Assert(h.State.StationId=="b1","newly stronger remaining region must precede the now weaker favorite");
        });
        check("auto-stop-or-manual-cancels-inflight-full-pass-and-late-callbacks",()=> {
            foreach(bool manual in new[]{false,true}) {
                var h=new Harness(Harness.Map(stations:10));h.Auto();h.Frame(0);h.Fail();long old=h.State.Generation;
                h.Send(manual?new SetManual():new Stop());int count=h.Plays.Count;
                h.Send(new AudioFeedback(old,AudioFeedbackKind.Failed));h.Send(new AudioFeedback(old,AudioFeedbackKind.Playing));
                DriveTo(h,h.Now+180000);h.Frame(10000);
                Harness.Assert(h.Plays.Count==count&&!h.State.PlayRequested&&h.State.Playback==PlaybackState.Stopped,"cancelled pass cannot advance to its untried addresses");
            }
        });
        check("auto-temporary-empty-coverage-preserves-tried-addresses-and-deadline",()=> {
            var map=new RadioMap("ets2:profile:dlc",[new("ca","a","a",0,0)],[new("a")],
                [new("a1","a",RelativeRadius:.1),new("a2","a",RelativeRadius:.1)]);
            var h=new Harness(map);h.Auto();h.Frame(0);h.Fail();h.Fail();long due=h.Now+60000;
            h.Frame(2000);h.Frame(0);
            Harness.Assert(h.Plays.Count==2&&h.State.Playback==PlaybackState.WaitingForStations&&h.State.RetryInMilliseconds==due-h.Now,"leaving and reentering coverage cannot restart tried addresses before the deadline");
            DriveTo(h,due);Harness.Assert(h.Plays.Count==3,"deadline still starts the next full pass after coverage returns");
        });
        check("auto-new-zone-bypasses-old-wait-without-Play",()=> {
            var h=new Harness();h.Auto();h.Frame(0);h.Fail();h.Fail();
            Harness.Assert(h.State.Playback==PlaybackState.WaitingForStations,"old region exhausted");
            var old=h.State.Generation;h.Frame(10000);
            Harness.Assert(h.State.StationId=="b1"&&h.Plays.Count==3&&h.State.Playback==PlaybackState.Buffering&&h.State.RetryInMilliseconds is null,"new zone starts immediately");
            h.Send(new AudioFeedback(old,AudioFeedbackKind.Playing));Harness.Assert(h.State.Playback==PlaybackState.Buffering,"stale success cannot revive failed zone");
        });
        check("auto-new-zone-cancels-old-inflight-generation",()=> {
            var h=new Harness();h.Auto();h.Frame(0);long old=h.State.Generation;h.Frame(10000);
            h.Send(new AudioFeedback(old,AudioFeedbackKind.Failed));
            Harness.Assert(h.State.StationId=="b1"&&h.Plays.Count==2&&h.State.Playback==PlaybackState.Buffering,"inflight failure does not replace new station");
        });
        check("auto-stop-and-manual-cancel-all-later-recovery",()=> {
            foreach(bool manual in new[]{false,true}) {
                var h=new Harness();h.Auto();h.Frame(0);h.Fail();h.Fail();
                h.Send(manual?new SetManual():new Stop());int count=h.Plays.Count;
                DriveTo(h,h.Now+900000);h.Frame(10000);h.Send(new Tick());
                Harness.Assert(h.Plays.Count==count&&!h.State.PlayRequested&&h.State.RetryInMilliseconds is null,"cancelled waiting restarted");
            }
        });
        check("auto-map-change-cancels-old-deadline",()=> {
            var h=new Harness();h.Auto();h.Frame(0);h.Fail();h.Fail();
            h.Send(new ChangeMap(Harness.Map("ets2:profile:quper-260")));int count=h.Plays.Count;
            h.Advance(900000);Harness.Assert(h.Plays.Count==count&&h.State.RetryInMilliseconds is null,"map change retained old timer");
        });
        check("auto-pause-and-stale-wait-for-three-fresh-frames",()=> {
            var h=new Harness(Harness.Map(stations:1));h.Auto();h.Frame(0);h.Fail();
            h.Frame(0,paused:true);h.Advance(70000);Harness.Assert(h.Plays.Count==1,"stale or paused started retry");
            h.Frame(0);h.Send(new Tick());h.Frame(0);h.Send(new Tick());Harness.Assert(h.Plays.Count==1,"freshness gate bypassed");
            h.Frame(0);h.Send(new Tick());Harness.Assert(h.Plays.Count==2,"overdue retry did not resume after third frame");
        });
        check("auto-resume-does-not-shorten-future-backoff",()=> {
            var h=new Harness(Harness.Map(stations:1));h.Auto();h.Frame(0);h.Fail();long due=h.Now+60000;
            h.Frame(0,paused:true);h.Frame(0);h.Frame(0);h.Frame(0);h.Send(new Tick());
            Harness.Assert(h.Plays.Count==1&&h.State.RetryInMilliseconds==due-h.Now,"pause shortened pending backoff");
        });
        check("auto-shared-address-budget-survives-explicit-Play",()=> {
            var h=new Harness(Harness.Map(stations:1));h.Auto();h.Frame(0);
            for(int i=0;i<3;i++){h.Fail();h.Send(new Play());}
            Harness.Assert(h.Plays.Count==3&&h.State.Playback==PlaybackState.WaitingForStations&&h.State.RetryInMilliseconds>=300000,"Play bypassed rolling address budget or temporary quarantine");
        });
        check("auto-respects-existing-manual-quarantine",()=> {
            var h=new Harness(Harness.Map(stations:1));h.Send(new SelectManual("a1"));h.Fail();h.Advance(1000);h.Fail();h.Advance(2000);h.Fail();
            h.Auto();h.Frame(0);Harness.Assert(h.Plays.Count==3&&h.State.Playback==PlaybackState.WaitingForStations&&h.State.RetryInMilliseconds>290000,"Auto bypassed manual quarantine");
        });
        check("auto-address-aliases-count-once-per-round",()=> {
            var map=new RadioMap("ets2:profile:dlc",[new("c","a","a",0,0)],[new("a")],[new("a1","a"),new("alias","a"),new("a2","a")],new Dictionary<string,string>{{"a1","same"},{"alias","same"},{"a2","other"}});
            var h=new Harness(map);h.Auto();h.Frame(0);h.Fail();h.Fail();
            Harness.Assert(h.Plays.Count==2&&h.State.Playback==PlaybackState.WaitingForStations,"aliases evaded round limit");
        });
        check("auto-success-clears-backoff-and-steady-frames-do-not-retune",()=> {
            var h=new Harness(Harness.Map(stations:1));h.Auto();h.Frame(0);h.Fail();DriveTo(h,h.Now+60000);h.Playing();
            int count=h.Plays.Count;DriveTo(h,h.Now+10000);Harness.Assert(h.Plays.Count==count,"steady frames restarted successful station");
            h.Fail();Harness.Assert(h.State.RetryInMilliseconds==60000,"successful stream did not reset backoff");
        });
        check("auto-button-does-not-reset-pending-backoff",()=> {
            var h=new Harness(Harness.Map(stations:1));h.Auto();h.Frame(0);h.Fail();
            for(int i=0;i<20;i++)h.Send(new SetAuto());
            Harness.Assert(h.Plays.Count==1&&h.State.RetryInMilliseconds==60000,"repeated Auto button bypassed waiting");
        });
    }
    static void DriveTo(Harness h,long target)
    {
        while(h.Now+250<=target)h.Frame(0);
        h.Send(new Tick(),target);
    }
}
