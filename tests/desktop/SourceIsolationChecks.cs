using System.IO;
using TruckRadio.Application;
using TruckRadio.Desktop;
using TruckRadio.Data;
using TruckRadio.Domain;
using TruckRadio.Telemetry;

internal static partial class Program
{
    private static async Task SourceIsolationChecks()
    {
        Directory.CreateDirectory(lab);
        var traces=new List<object>();
        var outcomes=new Dictionary<int,string>();
        foreach(int selected in new[]{0,1})foreach(bool reversed in new[]{false,true}) {
            var endpoints=new[]{new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true),new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true)};
            using var a=new LabPublisher(endpoints[0]);using var b=new LabPublisher(endpoints[1]);
            var readers=endpoints.Select(e=>new MappedTelemetryReader(e)).ToArray();
            long now=0,sample=0;int factories=0;RadioSession? session=null;
            var vm=LabModel(root,p=>session=LabSession(p,_=>{factories++;return new FakePlayer();},milliseconds:()=>now),
                new DesktopSettingsStore(Path.Combine(lab,$"preferences-{selected}-{reversed}")));
            try {
                await vm.InitializeAsync();
                var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
                var preset=GeographyPreset.Load(Path.Combine(root,GeographyPreset.RelativePath),package);
                await session!.PrepareAsync(preset.ProfileId,preset.ArrayIds);
                var cities=new[]{session.Map.Cities.First(c=>c.RegionId=="ets2:region:france"),session.Map.Cities.First(c=>c.RegionId=="ets2:region:sweden")};
                TelemetryFrame[] Publish() {
                    sample++;a.Publish(sample,cities[0].X,cities[0].Z);b.Publish(sample,cities[1].X,cities[1].Z);
                    var frames=readers.Select(r=>r.Read()).ToArray();
                    Assert(frames.All(r=>r.Status==TelemetryReadStatus.Accepted&&r.ReadOnlyView),"both laboratory mappings yield independent read-only frames");
                    var result=frames.Select(r=>r.Frame!).ToArray();
                    return reversed?result.Reverse().ToArray():result;
                }
                async Task Send(RadioEvent input){now+=250;await session!.DispatchAsync(input);await vm.TickAsync();}
                await Send(new SetAuto());await Send(new Play());
                await Send(new Frames(Publish()));
                Assert(vm.Current!.Connection==ConnectionState.Ambiguous&&vm.SourceSummary=="Источник неоднозначен"&&vm.Source.Contains("Неоднозначный"),"two mappings expose ambiguity in real view-model labels");
                Assert(factories==0&&vm.Current.RegionId is null,"ambiguous input never starts audio or chooses the first source");
                await Send(new SelectSource(endpoints[selected].MappingName));
                for(int i=0;i<3;i++) {
                    await Send(new Frames(Publish()));
                    Assert(i==2?vm.Current!.Connection==ConnectionState.Driving:vm.Current!.Connection==ConnectionState.WaitingForDriving,"explicit endpoint requires three fresh selected frames");
                    if(i<2)Assert(factories==0,"unselected frames cannot complete selected endpoint gate");
                }
                bool FromSelectedPosition(int index) {
                    var expected=CoverageCalculator.Evaluate(new(cities[index].X,cities[index].Z),session.Map.Cities,session.Map.Regions,session.Map.Stations);
                    var other=CoverageCalculator.Evaluate(new(cities[1-index].X,cities[1-index].Z),session.Map.Cities,session.Map.Regions,session.Map.Stations);
                    return expected.AvailableStations.Any(s=>s.Id==vm.Current!.StationId)&&!other.AvailableStations.Any(s=>s.Id==vm.Current!.StationId)&&
                        vm.Current!.Q==expected.Regions.Single(r=>r.RegionId==vm.Current.RegionId).Q;
                }
                Assert(FromSelectedPosition(selected)&&factories==1,$"selected mapping alone determines geography and first audio request: region={vm.Current!.RegionId}, factories={factories}, requested={vm.Current.PlayRequested}");
                string outcome=$"{vm.Current.Connection}|{vm.Current.RegionId}|{vm.Current.StationId}|{vm.Current.Q}";
                if(outcomes.TryGetValue(selected,out var previous))Assert(previous==outcome,"reversing candidate order reproduces the same endpoint selection and station");
                else outcomes[selected]=outcome;
                for(int i=0;i<20;i++) {
                    await Send(new Frames(Publish()));
                    Assert(FromSelectedPosition(selected)&&factories==1,"repeated competing frames cannot blend position or reopen audio");
                }
                int other=1-selected;long oldGeneration=vm.Current.Generation;
                await Send(new SelectSource(endpoints[other].MappingName));
                await Send(new AudioFeedback(oldGeneration,AudioFeedbackKind.Playing));
                Assert(vm.Current.Generation!=oldGeneration&&vm.Current.Playback!=PlaybackState.Playing,"endpoint switch cancels pending playback and rejects late source feedback");
                for(int i=0;i<3;i++)await Send(new Frames(Publish()));
                Assert(vm.Current.Connection==ConnectionState.Driving&&FromSelectedPosition(other),"switching explicit endpoint reopens gate and changes only to the chosen position");
                // Feed only the unselected endpoint; never substitute it for a missing selection.
                var frames=Publish();var unselected=frames.Single(f=>f.SourceId==endpoints[selected].MappingName);
                await Send(new Frames([unselected]));
                Assert(vm.Current.Connection==ConnectionState.Disconnected,"missing selected endpoint does not fall back to the other writer");
                await Send(new SelectSource(null));await Send(new Frames(Publish()));
                Assert(vm.Current.Connection==ConnectionState.Ambiguous,"clearing explicit selection restores visible ambiguity");
                traces.Add(new{selected,reversed,outcome,finalConnection=vm.Current.Connection.ToString(),physicalAudio=false});
            } finally {await vm.CloseAsync();}
        }

        var first=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);
        var second=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);
        using(var writer=new LabPublisher(first)) {
            writer.Publish(1,123.25,-456.5);
            var reader=new MappedTelemetryReader(first);Assert(reader.Read().Status==TelemetryReadStatus.Accepted,"pinned endpoint accepts its own identity");
            writer.Publish(LabPublisher.Encode(second,2,99999,-99999));
            var wrongSession=reader.Read();Assert(wrongSession.Status==TelemetryReadStatus.IdentityMismatch&&wrongSession.Frame is null,"foreign UUID written into chosen mapping yields no frame");
            var otherPid=new TelemetryEndpoint(Environment.ProcessId+1,first.Session,true);
            writer.Publish(LabPublisher.Encode(otherPid,3,99999,-99999));
            var wrongPid=reader.Read();Assert(wrongPid.Status==TelemetryReadStatus.IdentityMismatch&&wrongPid.Frame is null,"foreign PID written into chosen mapping yields no frame");
            writer.Publish(4,123.25,-456.5);Assert(reader.Read().Frame?.X==123.25,"identity rejection does not poison a subsequent valid own frame");
        }
        string Line(TelemetryEndpoint e)=>$@"Local\TruckRadio.Telemetry.v1.ets2.{e.WriterPid}.{e.Session:N}";
        foreach(string text in new[]{Line(first)+"\n"+Line(second),Line(second)+"\n"+Line(first)})
            Assert(GameDiscovery.Parse(text,first.WriterPid) is null,"discovery rejects two sessions for one PID regardless of log order");
        Assert(GameDiscovery.Parse(Line(first)+"\n"+Line(first),first.WriterPid)?.Session==first.Session,"duplicate log lines do not invent a competing session");
        Assert(GameDiscovery.Parse(Line(first),first.WriterPid+1) is null,"endpoint from another process cannot be discovered for selected PID");

        var coordinator=new RadioCoordinator(new RadioMap("ets2:profile:dlc",[new("c","town","r",0,0)],[new("r")],[new("s","r")]));
        long time=0;
        TelemetryFrame Frame(long seq,string sessionId)=>new("ets2","1.61.1.9",1,"same-source",sessionId,seq,seq*250,true,false,true,0,0);
        void Dispatch(RadioEvent input){time+=250;coordinator.Dispatch(time,input);}
        Dispatch(new SelectSource("same-source"));
        for(int i=1;i<=3;i++)Dispatch(new Frames([Frame(i,"old")]));
        Assert(coordinator.State.Connection==ConnectionState.Driving,"initial session established for shared logical source");
        Dispatch(new Frames([Frame(4,"old"),Frame(1,"new")]));
        Assert(coordinator.State.Connection==ConnectionState.Ambiguous,"two sessions under selected logical source remain ambiguous");
        for(int i=2;i<=4;i++)Dispatch(new Frames([Frame(i,"new")]));
        Assert(coordinator.State.Connection==ConnectionState.Driving,"unique replacement session requires fresh gate before use");
        Dispatch(new Frames([Frame(5,"old")]));
        Assert(coordinator.State.Connection!=ConnectionState.Driving,"retired session cannot replace its successor with a late frame");
        SaveNew("source-isolation-results.json",new{passed=true,checks,traces,sourceOrderPermutations=4,physicalAudio=false,liveGame=false,gameFilesChanged=false});
    }
}
