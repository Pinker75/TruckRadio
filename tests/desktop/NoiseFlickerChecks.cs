using System.IO;
using System.Windows.Controls;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Desktop;
using TruckRadio.Domain;
using TruckRadio.Telemetry;

internal static partial class Program
{
    private static async Task NoiseFlickerChecks()
    {
        Directory.CreateDirectory(lab);
        static void RenderFrames(ReceptionMixer mixer,int frames){var samples=new float[960];while(frames>0){int n=Math.Min(frames,480);mixer.Render(samples.AsSpan(0,n*2));frames-=n;}}
        var evidence=new List<object>();
        foreach(var (signal,expected) in new[]{(100d,0d),(85d,.15),(60d,.4),(20d,.8),(0d,1d)}) {
            var mixer=new ReceptionMixer(17);mixer.BeginSwitch(1,1);RenderFrames(mixer,4500*48);_ =mixer.TakeReplacement();
            double q=Math.Sqrt(1-signal/100+.15);
            mixer.Reception(ReceptionCalculator.Evaluate(q,1,1,.5),1);
            var samples=new float[96000];mixer.Render(samples);double rms=Math.Sqrt(samples.Average(v=>(double)v*v));
            Assert(Math.Abs(mixer.State.GeographicNoiseGain-expected)<1e-12&&Math.Abs(rms-expected/Math.Sqrt(3))<.003,"actual PCM noise follows original curve at signal "+signal);
            Assert(samples.All(v=>float.IsFinite(v)&&Math.Abs(v)<=1),"noise PCM remains bounded at signal "+signal);
            evidence.Add(new{signal,expected,rms});
            mixer.SetVolume(0);mixer.Render(samples);Assert(samples.All(v=>v==0),"master mute silences original-level noise at signal "+signal);
            mixer.SetVolume(.2);mixer.Render(samples);Assert(Math.Abs(mixer.State.GeographicNoiseGain-expected*.2)<1e-12,"master volume scales original-level noise linearly at signal "+signal);
            mixer.Stop(2);mixer.Render(samples);Assert(samples.All(v=>v==0),"Stop silences original-level noise at signal "+signal);
        }
        var endpoint=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);using var writer=new LabPublisher(endpoint);
        var fake=new FakePlayer();RadioSession? session=null;long now=0,sample=0;
        var vm=new RadioViewModel(root,p=>session=LabSession(p,_=>fake,endpoint:endpoint,milliseconds:()=>now),liveEndpoint:endpoint);
        try {
            await vm.InitializeAsync();var city=session!.Map.Cities.First(c=>c.RegionId=="ets2:region:france");
            async Task Frame(double x,double z){now+=100;writer.Publish(++sample,x,z);await vm.TickAsync();}
            for(int i=0;i<3;i++)await Frame(city.X,city.Z);
            vm.Selected=vm.Visible.First(r=>r.Entry.RegionId==city.RegionId);var chosen=vm.Selected;
            var play=new Button{Command=vm.PlayCommand};int toggles=0,busyChanges=0,listChanges=0,selectionChanges=0;
            play.IsEnabledChanged+=(_,_)=>toggles++;
            vm.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(vm.Busy))busyChanges++;if(e.PropertyName==nameof(vm.Visible))listChanges++;if(e.PropertyName==nameof(vm.Selected))selectionChanges++;};
            var visible=vm.Visible;
            for(int i=0;i<24;i++)await Frame(city.X,city.Z);
            Assert(play.IsEnabled&&toggles==0&&busyChanges==0,"24 background polls never dim an available command or toggle user Busy");
            Assert(ReferenceEquals(visible,vm.Visible)&&ReferenceEquals(chosen,vm.Selected)&&listChanges==0&&selectionChanges==0,"unchanged polls preserve station collection, rows and selection");
            var originalRows=vm.Visible.ToDictionary(r=>r.Entry.Id);var originalIds=originalRows.Keys.ToHashSet();WorldPosition? shifted=null;
            for(int step=1;step<=80&&shifted is null;step++)foreach(var (dx,dz) in new[]{(1,0),(-1,0),(0,1),(0,-1)}) {
                var point=new WorldPosition(city.X+dx*step*500,city.Z+dz*step*500);
                var coverage=CoverageCalculator.Evaluate(point,session.Map.Cities,session.Map.Regions,session.Map.Stations);
                var region=coverage.Regions.FirstOrDefault(r=>r.RegionId==city.RegionId);
                if(region is not null&&StationReception.Percent(region.Q) is >20 and <95&&StationReception.Eligible(coverage).SetEquals(originalIds)){shifted=point;break;}
            }
            Assert(shifted is not null,"signal-change fixture retains exactly the same available station IDs");
            int signalUpdates=0;chosen!.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(StationRow.SignalText))signalUpdates++;};
            for(int i=0;i<24;i++)await Frame(shifted!.X+i*.01,shifted.Z);
            Assert(vm.Visible.All(row=>ReferenceEquals(originalRows[row.Entry.Id],row))&&ReferenceEquals(chosen,vm.Selected)&&selectionChanges==0&&signalUpdates>0&&chosen.Signal<100,"moving signal can reorder rows but reuses their objects and preserves selection");
            visible=vm.Visible;int settledChanges=listChanges;
            for(int i=0;i<3;i++)await Frame(shifted!.X,shifted.Z);
            Assert(ReferenceEquals(visible,vm.Visible)&&listChanges==settledChanges,"unchanged signal order never replaces the list after a real reorder");
            Assert(toggles==0&&busyChanges==0,"moving telemetry also leaves available controls steadily enabled");
            vm.FavoriteRowCommand.Execute(chosen);await Until(()=>!vm.Busy);
            Assert(chosen.Favorite&&ReferenceEquals(chosen,vm.Selected)&&ReferenceEquals(visible,vm.Visible),"favorite update changes the existing row without losing selection");
            Assert(busyChanges==2,"real favorite operation still reports Busy then completion");
            vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);int starts=fake.Actions.Count(a=>a.Kind==AudioActionKind.Play);long generation=vm.Current!.Generation;
            for(int i=0;i<8;i++)await Frame(shifted!.X,shifted.Z);
            Assert(starts==fake.Actions.Count(a=>a.Kind==AudioActionKind.Play)&&generation==vm.Current!.Generation,"background updates never restart the active stream");
            vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(!vm.Current!.PlayRequested,"Stop remains immediately available");
            busyChanges=0;toggles=0;
            for(int i=0;i<3;i++)await Frame(2_000_000,2_000_000);
            Assert(!play.IsEnabled&&vm.Visible.Count==0&&busyChanges==0&&toggles==1,"real loss of geographical availability disables Play once without Busy flicker");
            for(int i=0;i<3;i++)await Frame(city.X,city.Z);
            Assert(vm.Visible.Count>0&&!vm.Current!.PlayRequested,"restored availability never overrides Stop");
        }finally{await vm.CloseAsync();}
        SaveNew("noise-flicker-results.json",new{passed=true,checks,evidence,visibleWindows=false,physicalAudio=false,liveGame=false});
    }
}
