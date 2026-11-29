using System.Diagnostics;
using System.IO;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Desktop;
using TruckRadio.Domain;
using TruckRadio.Telemetry;

internal static partial class Program
{
    private static async Task AutoRecoveryWindowChecks(Uri origin)
    {
        var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");
        var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
        foreach(string scenario in new[]{"404","timeout","waiting","tenth"}) {
            string? first=null;
            var attempted=new List<string>();
            bool recoverAfterWaiting=scenario=="waiting";
            var endpoint=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);
            using var writer=new LabPublisher(endpoint);long now=0,sample=0;bool online=false;
            var sink=new SilentSink();MixedAudioPlayer? mixed=null;RadioSession? session=null;
            var vm=LabModel(root,p=>session=LabSession(p,_=>mixed=new MixedAudioPlayer(native,manifest,
                id=>{first??=id;if(!attempted.Contains(id))attempted.Add(id);return new(new Uri(origin,online||!recoverAfterWaiting&&(scenario=="tenth"?attempted.Count>=10:id!=first)?"/tone/high":scenario=="timeout"?"/auto/body-stall":"/nonexistent"),AudioFormat.Auto);},origin,sink,
                originalNoise:OriginalRadioNoise.Load(Path.Combine(root,"data/audio/local-radio"))),
                endpoint:endpoint,milliseconds:()=>now),liveEndpoint:endpoint);
            try {
                await vm.InitializeAsync();
                var city=session!.Map.Cities.First(c=>c.RegionId=="ets2:region:france");
                var recoveryMap=session.Map;
                if(recoverAfterWaiting||scenario=="tenth") {
                    var ten=session.Map.Stations.Where(s=>s.Playable&&s.RegionId==city.RegionId)
                        .GroupBy(s=>session.Map.StreamKeys[s.Id]).Select(g=>g.First()).Take(10).ToArray();
                    Assert(ten.Length==10,"full-pass integration has ten distinct real-catalog address identities");
                    recoveryMap=new RadioMap(session.Map.ProfileId,session.Map.Cities,session.Map.Regions,ten,session.Map.StreamKeys);
                    await session.DispatchAsync(new ChangeMap(recoveryMap));
                }
                async Task Tick(long delta=50) {now+=delta;writer.Publish(++sample,city.X,city.Z);await vm.TickAsync();}
                async Task Wait(Func<bool> condition,int seconds=90) {
                    var watch=Stopwatch.StartNew();
                    while(!condition()){if(watch.Elapsed.TotalSeconds>seconds)throw new TimeoutException($"Auto recovery integration timeout: {scenario}, starts={mixed?.Status.StartedSessions}, state={vm.Current?.Playback}");await Tick();await Task.Delay(25);}
                }
                for(int i=0;i<3;i++)await Tick();
                vm.AutoCommand.Execute(null);await Until(()=>!vm.Busy);
                vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);
                if(recoverAfterWaiting) {
                    await Wait(()=>vm.Current?.Playback==PlaybackState.WaitingForStations);
                    Assert(vm.Current is {PlayRequested:true,RetryInMilliseconds:>0}&&vm.Status.Contains("Станции сейчас недоступны")&&vm.Error.Length==0&&vm.ErrorLogPath is not null,"all HTTP failures become nonblocking Auto waiting with a safe diagnostic journal");
                    int expectedAddresses=CoverageCalculator.Evaluate(new(city.X,city.Z),recoveryMap.Cities,recoveryMap.Regions,recoveryMap.Stations)
                        .AvailableStations.Where(s=>s.Playable&&s.RegionId!="global").Select(s=>recoveryMap.StreamKeys[s.Id]).Distinct().Count();
                    Assert(expectedAddresses>4&&mixed!.Status.StartedSessions==expectedAddresses&&!mixed.MixedCapture.Mixer.Running,"Auto exhausts all available unique addresses before waiting and leaves no transition noise");
                    long frames=sink.Frames;await Task.Delay(100);
                    Assert(sink.Frames==frames,"waiting does not keep writing noise to the output");
                    long starts=mixed!.Status.StartedSessions;
                    long remaining=vm.Current!.RetryInMilliseconds!.Value;
                    await Tick(remaining-1000);await Tick(250);await Tick(250);await Tick(250);
                    Assert(mixed.Status.StartedSessions==starts,"fresh telemetry cannot start recovery before the scheduled deadline");
                    online=true;await Tick(250);
                    await Wait(()=>vm.Current?.Playback==PlaybackState.Playing&&mixed.Capture is {Frames:>12000} pcm&&pcm.Generation==vm.Current.Generation);
                    Assert(vm.Error.Length==0&&vm.ConnectionNotice.Length==0&&vm.Current!.PlayRequested,"server recovery returns real PCM and clears old network notice without Play");
                } else {
                    await Wait(()=>vm.Current?.Playback==PlaybackState.Playing&&mixed?.Capture is {Frames:>12000} pcm&&pcm.Generation==vm.Current.Generation);
                    int expected=scenario=="tenth"?10:2;
                    Assert(vm.Current!.StationId!=first&&mixed!.Status.StartedSessions==expected&&vm.Error.Length==0,"unavailable Auto station falls through to real decoded alternative without repeated Play: "+scenario);
                    Assert(attempted.Select(id=>session!.Map.StreamKeys[id]).Distinct().Count()==expected,"real recovery attempts distinct addresses before successful PCM: "+scenario);
                }
                vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);long stopped=mixed!.Status.StartedSessions;
                await Tick(600000);await Tick();await Tick();await Tick();await Task.Delay(100);
                Assert(vm.Current is {PlayRequested:false,Playback:PlaybackState.Stopped}&&mixed.Status.StartedSessions==stopped&&!mixed.MixedCapture.Mixer.Running,"Stop cancels all future Auto work even after a large clock advance");
            } finally {await vm.CloseAsync();}
            Assert(sink.Disposals==1,"Auto recovery window closes its owned audio output once");
        }
        var fatalEndpoint=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);
        using(var writer=new LabPublisher(fatalEndpoint)) {
            long now=0,sample=0;RadioSession? session=null;MixedAudioPlayer? mixed=null;
            var vm=LabModel(root,p=>session=LabSession(p,_=>mixed=new MixedAudioPlayer(native,manifest,
                _=>new(new Uri(origin,"/tone/high"),AudioFormat.Auto),origin,new DiagnosticSink {Fail=true}),
                endpoint:fatalEndpoint,milliseconds:()=>now),liveEndpoint:fatalEndpoint);
            try {
                await vm.InitializeAsync();var city=session!.Map.Cities.First(c=>c.RegionId=="ets2:region:france");
                async Task Tick(){now+=100;writer.Publish(++sample,city.X,city.Z);await vm.TickAsync();}
                for(int i=0;i<3;i++)await Tick();
                vm.AutoCommand.Execute(null);await Until(()=>!vm.Busy);vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);
                var watch=Stopwatch.StartNew();
                while(vm.Error.Length==0&&watch.Elapsed.TotalSeconds<5){await Tick();await Task.Delay(25);}
                Assert(vm.Error.Contains("Ошибка вывода звука")&&vm.Current is {PlayRequested:false,Playback:PlaybackState.Stopped},"actual output failure keeps its specific message and stops Auto instead of being hidden as station waiting");
                long starts=mixed!.Status.StartedSessions;now+=600000;for(int i=0;i<4;i++)await Tick();
                Assert(mixed.Status.StartedSessions==starts,"fatal device failure does not generate automatic retry loops");
            } finally {await vm.CloseAsync();}
        }
        SaveNew("auto-recovery-integration.json",new {passed=true,physicalAudio=false,publicStreams=false,virtualBackoffClock=true});
    }
}
