using TruckRadio.Application;
using TruckRadio.Domain;

static class ReceptionPauseChecks
{
    public static void Run(Action<string,Action> check)
    {
        Harness Ready() {
            var map=new RadioMap("ets2:profile:dlc",[new("ca","towna","a",0,0),new("cb","townb","b",20000,0)],
                [new("a"),new("b")],[new("a1","a"),new("a2","a"),new("b1","b")]);
            var h=new Harness(map);h.Auto();h.Frame(6500);h.Playing(.7);return h;
        }
        check("reception-pause-keeps-effects-without-auto-switch",()=>{
            var h=Ready();var generation=h.State.Generation;var plays=h.Plays.Count;
            var q=h.State.Q;
            for(int i=0;i<20;i++)h.Frame(10000,paused:true);
            var actions=h.Actions.Where(a=>a.Kind==AudioActionKind.Reception&&a.AtMilliseconds>250).ToArray();
            Harness.Assert(actions.Length==20&&actions.All(a=>a.Q==q&&a.Levels?.PlayerFadeMilliseconds is >=700 and <=1700),
                "fresh pause continues dips at last confirmed driving position");
            Harness.Assert(h.State.Generation==generation&&h.Plays.Count==plays&&h.State.Connection==ConnectionState.Paused,
                "paused audio must never drive Auto selection");
            h.Send(new SetVolume(.4));
            Harness.Assert(h.Actions.Last().Kind==AudioActionKind.Reception&&h.Actions.Last().MasterVolume==.4,"paused volume updates effects");
        });
        check("reception-pause-manual-region-uses-confirmed-position",()=>{
            var h=Ready();h.Frame(6500,paused:true);h.Send(new SelectManual("b1"));
            var play=h.Plays.Last();
            Harness.Assert(play.Q is >1&&play.Levels is not null,"manual region on pause recalculates its own reception");
        });
        check("reception-pause-cannot-reuse-invalid-or-replaced-position",()=>{
            foreach(var fault in new[]{"stale","source","session","load","teleport","invalid","inactive","profile"}) {
                var h=Ready();h.Frame(6500,paused:true);
                switch(fault) {
                    case "stale":h.Advance(3001);break;
                    case "source":h.Send(new SelectSource("source"));break;
                    case "profile":h.Send(new ChangeMap(Harness.Map("ets2:profile:quper-260")));h.Send(new SelectManual("a1"));break;
                    default:
                        var f=Harness.Raw(3,6500) with {Paused=true};
                        f=fault switch {
                            "session"=>f with {SessionId="new"},
                            "load"=>f with {PositionEvent=PositionEvent.Load},
                            "teleport"=>f with {PositionEvent=PositionEvent.Teleport},
                            "invalid"=>f with {PositionValid=false},
                            _=>f with {Active=false}
                        };
                        h.Send(new Frames([f]),h.Now+250);break;
                }
                int before=h.Actions.Count;
                h.Send(new SetVolume(.6));
                h.Frame(6500,paused:true);
                Harness.Assert(!h.Actions.Skip(before).Any(a=>a.Kind==AudioActionKind.Reception),"obsolete paused coordinates after "+fault);
            }
        });
        check("reception-resume-still-requires-three-driving-frames",()=>{
            var h=Ready();h.Frame(6500,paused:true);int before=h.Actions.Count;
            h.Frame(20000);h.Frame(20000);
            Harness.Assert(!h.Actions.Skip(before).Any(a=>a.Kind==AudioActionKind.Reception||a.Kind==AudioActionKind.Play),"resume gate protects geography");
            h.Frame(20000);
            Harness.Assert(h.State.Connection==ConnectionState.Driving&&h.State.StationId=="b1","third frame restores Auto");
        });
    }
}
