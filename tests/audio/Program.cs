using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using TruckRadio.Application;
using TruckRadio.Audio;

var root=Path.GetFullPath(args[0]);var origin=new Uri(args[1]);var lab=args.Length>2?Path.GetFullPath(args[2]):Path.Combine(root,"lab/stage4a");
if(!lab.StartsWith(Path.Combine(root,"lab")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Evidence must remain under workspace lab");
Directory.CreateDirectory(lab);
var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");
var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
var checks=new List<object>();var evidence=new List<object>();
var filter=Environment.GetEnvironmentVariable("TRUCKRADIO_AUDIO_CHECK_FILTER");
async Task Check(string name,Func<Task> action) {if(filter is not null&&!name.StartsWith(filter,StringComparison.Ordinal))return;await action();checks.Add(new{name,passed=true});Console.WriteLine("PASS "+name);}
AudioService Service(Func<string,AudioSource?>? resolve=null)=>new(native,manifest,resolve??(id=>new(new Uri(origin,id),AudioFormat.Mp3)),origin);
static AudioAction Action(long order,long generation,AudioActionKind kind,string? id=null)=>new(order,0,generation,kind,id,null,null,null);
try
{
await Check("01-native-bundle-gate",()=>{
    using var doc=JsonDocument.Parse(File.ReadAllBytes(manifest));
    var rows=doc.RootElement.EnumerateArray().Select(x=>JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(x.GetRawText())!).ToArray();
    rows[0]["sha256"]=JsonSerializer.SerializeToElement(new string('0',64));
    var invalid=Path.Combine(lab,"bad-manifest.json");File.WriteAllText(invalid,JsonSerializer.Serialize(rows));
    bool rejected=false;try{NativeAudioBundle.Initialize(native,invalid);}catch(InvalidDataException){rejected=true;}
    Checks.Assert(rejected,"tampered manifest");NativeAudioBundle.Initialize(native,manifest);return Task.CompletedTask;
});
await Check("02-policy-initial-and-address-ranges",()=>{
    using var http=new ControlledHttp();
    foreach(var url in new[]{"file:///C:/synthetic","smb://example.invalid/share","http://localhost/","http://127.0.0.1/","http://[::1]/","http://10.0.0.1/","http://169.254.169.254/","http://100.64.0.1/","http://[fc00::1]/","http://[::ffff:127.0.0.1]/","http://u:p@example.invalid/","http://example.invalid/#fragment"}) {
        bool blocked=false;try{http.Validate(new Uri(url));}catch(InvalidDataException){blocked=true;}Checks.Assert(blocked,"initial address policy");
    }
    foreach(var ip in new[]{"0.1.2.3","10.0.0.1","127.0.0.1","169.254.169.254","172.16.0.1","192.168.0.1","192.0.2.1","198.51.100.1","203.0.113.1","100.64.0.1","224.0.0.1","240.0.0.1","::1","::ffff:127.0.0.1","fc00::1","fe80::1","2001:db8::1","2002:7f00:1::","3fff::1"})Checks.Assert(!ControlledHttp.PublicAddress(IPAddress.Parse(ip)),"special range");
    Checks.Assert(ControlledHttp.PublicAddress(IPAddress.Parse("8.8.8.8"))&&ControlledHttp.PublicAddress(IPAddress.Parse("2606:4700::1111")),"public range");
    return Task.CompletedTask;
});
await Check("03-dns-numeric-pin-rebind-mixed",async()=>evidence.Add(await DnsProbe.Run()));
await Check("04-redirect-and-hls-child-policy",async()=>{
    foreach(var path in new[]{"/policy/redirect","/policy/playlist","/controlled/key","/controlled/map","/controlled/master","/controlled/redirect-loop","/controlled/file-segment","/controlled/unsupported-drm"}) {
        using var input=new ControlledInput(origin);input.Start(new Uri(origin,path),"ts");
        await input.Producer.WaitAsync(TimeSpan.FromSeconds(15));Checks.Assert(input.Error is not null,"negative child URL accepted");
    }
});
await Check("05-callback-rewind-byte-contract",async()=>{
    using var input=new ControlledInput(origin);input.Start(new Uri(origin,"/stream/mp3"),"mpga");
    var expected=File.ReadAllBytes(Path.Combine(root,"lab/stage1/media/generated/low.mp3"));
    var pointer=Marshal.AllocHGlobal(65536);long position=0;
    try {
        while(position<5*1024*1024) {
            int count=input.Read(pointer,65536);Checks.Assert(count>0,"reader EOF");var bytes=new byte[count];Marshal.Copy(pointer,bytes,0,count);
            Checks.Assert(bytes.AsSpan().SequenceEqual(expected.AsSpan((int)position,count)),"callback bytes");position+=count;
        }
        Checks.Assert(!input.Seek(0)&&!input.Seek((ulong)(position+100000)),"invalid rewind");
        var target=position-8192;Checks.Assert(input.Seek((ulong)target),"recent rewind");
        var n=input.Read(pointer,4096);var recent=new byte[n];Marshal.Copy(pointer,recent,0,n);
        Checks.Assert(recent.AsSpan().SequenceEqual(expected.AsSpan((int)target,n)),"rewind bytes");
    } finally {input.Cancel();await input.Producer;Marshal.FreeHGlobal(pointer);}
});
await Check("06-six-formats-real-pcm-sixty-seconds",async()=>{
    var formats=new[]{("mp3",AudioFormat.Mp3),("aac-lc",AudioFormat.Aac),("he-aac",AudioFormat.Aac),("icy",AudioFormat.Mp3),("hls-ts",AudioFormat.HlsTransportStream),("hls-fmp4",AudioFormat.HlsFragmentedMp4)};
    var services=new List<AudioService>();var metrics=new List<object>();
    try {
        foreach(var (name,format) in formats) {
            var service=Service(_=>new(new Uri(origin,"/stream/"+name),format));services.Add(service);
            await service.ApplyAsync(Action(1,1,AudioActionKind.Play,name));
        }
        var watch=Stopwatch.StartNew();
        while(watch.Elapsed.TotalSeconds<60) {await Task.Delay(1000);if((int)watch.Elapsed.TotalSeconds%10==0)Console.WriteLine("PCM progress "+(int)watch.Elapsed.TotalSeconds+"s");}
        for(int i=0;i<services.Count;i++) {
            var pcm=services[i].Capture!;var feedback=services[i].DrainFeedback();
            Checks.Assert(pcm is not null&&pcm.Frames>=55L*48000&&pcm.NonzeroSamples>0&&pcm.FirstPcmMilliseconds>=0&&pcm.MaxGapMilliseconds<3000,"format PCM: "+formats[i].Item1);
            Checks.Assert(feedback.Any(f=>f.Kind==AudioFeedbackKind.Playing)&&!feedback.Any(f=>f.Kind==AudioFeedbackKind.Failed),"format feedback");
            metrics.Add(new{format=formats[i].Item1,pcm});
        }
        evidence.Add(new{formats=metrics,elapsedSeconds=watch.Elapsed.TotalSeconds,audioDeviceUsed=false});
    } finally {foreach(var service in services)await service.DisposeAsync();}
});
await Check("07-master-and-live-hls",async()=>{
    foreach(var path in new[]{"/controlled/ok-master","/controlled/live"}) {
        await using var service=Service(_=>new(new Uri(origin,path),AudioFormat.HlsTransportStream));
        await service.ApplyAsync(Action(1,1,AudioActionKind.Play,"hls"));await Task.Delay(8000);
        Checks.Assert(service.Capture is {Frames:>240000,NonzeroSamples:>0}&&!service.DrainFeedback().Any(f=>f.Kind==AudioFeedbackKind.Failed),"HLS master/live");
    }
});
await Check("08-fifty-coordinator-switches-and-stop",async()=>{
    // Distinct synthetic addresses exercise cancellation without evading the coordinator's
    // rolling three-attempt budget for any one address (tested separately with real 404s).
    await using var service=Service(id=>new(new Uri(origin,(int.Parse(id[1..])%2==0?"/tone/high":"/tone/low")+"?syntheticVariant="+id),AudioFormat.Mp3));
    var map=new RadioMap("ets2:profile:dlc",[new("c","town","r",0,0)],[new("r")],Enumerable.Range(1,50).Select(i=>new TruckRadio.Domain.RadioCandidate("s"+i,"r")));
    await using var host=new AudioCoordinatorHost(new(map),service);
    var watch=Stopwatch.StartNew();
    for(int i=1;i<=50;i++) {await host.DispatchAsync(watch.ElapsedMilliseconds,new SelectManual("s"+i));await Task.Delay(200);}
    await host.FlushAsync();
    await Checks.Until(async()=>{
        await host.DispatchAsync(watch.ElapsedMilliseconds,new Tick());return host.State.Playback==PlaybackState.Playing&&service.Capture is {Frames:>48000};
    });
    var pcm=service.Capture!;Checks.Assert(pcm.Generation==host.State.Generation&&Math.Abs(pcm.FrequencyHz-880)<35,"last generation PCM");
    var stopped=Stopwatch.StartNew();await host.DispatchAsync(watch.ElapsedMilliseconds,new Stop());double ack=stopped.Elapsed.TotalMilliseconds;
    await host.FlushAsync();double complete=stopped.Elapsed.TotalMilliseconds;var before=service.Capture;
    await Task.Delay(500);Checks.Assert(service.Capture==before&&host.State.Playback==PlaybackState.Stopped,"PCM continued after stop");
    Checks.Assert(ack<100&&complete<1000&&service.Status.StartedSessions==service.Status.RetiredSessions,"switch/stop budgets");
    evidence.Add(new{switches=50,stopAckMilliseconds=ack,stopCompletionMilliseconds=complete,finalPcm=pcm,status=service.Status});
});
await Check("09-submit-cancel-mutes-before-native-completion",async()=>{
    await using var service=Service();await service.ApplyAsync(Action(1,1,AudioActionKind.Play,"/stream/mp3"));
    await Checks.Until(()=>Task.FromResult(service.Capture is {Frames:>24000}));
    var stop=service.ApplyAsync(Action(2,2,AudioActionKind.Stop));var count=service.Capture!.Frames;
    await Task.Delay(100);Checks.Assert(service.Capture!.Frames==count,"old callback accepted after submission");await stop;
    Checks.Assert(service.DrainFeedback().Count==0,"stale feedback retained");
});
await Check("10-stalled-source-cancel-and-dispose",async()=>{
    var service=Service(_=>new(new Uri(origin,"/stall"),AudioFormat.Mp3));
    await service.ApplyAsync(Action(1,1,AudioActionKind.Play,"stall"));await Task.Delay(300);
    var watch=Stopwatch.StartNew();await service.ApplyAsync(Action(2,2,AudioActionKind.Stop)).WaitAsync(TimeSpan.FromSeconds(15));
    await service.DisposeAsync();Checks.Assert(watch.Elapsed.TotalSeconds<15&&service.Status.ActiveGeneration is null,"stall cancellation");
    evidence.Add(new{stallCancelMilliseconds=watch.Elapsed.TotalMilliseconds});
});
await Check("11-terminal-failure-coordinator-retry-and-stop",async()=>{
    await using var service=Service(_=>new(new Uri(origin,"/nonexistent"),AudioFormat.Mp3));
    var map=new RadioMap("ets2:profile:dlc",[new("c","town","r",0,0)],[new("r")],[new("s","r")]);
    await using var host=new AudioCoordinatorHost(new(map),service);long at=0;
    await host.DispatchAsync(at,new SelectManual("s"));
    for(int attempt=1;attempt<=3;attempt++) {
        await host.FlushAsync();
        await Checks.Until(async()=>{await host.DispatchAsync(at,new Tick());return host.State.Playback is PlaybackState.RetryWaiting or PlaybackState.AllStreamsFailed;});
        if(attempt<3){at+=attempt==1?1000:2000;await host.DispatchAsync(at,new Tick());}
    }
    Checks.Assert(host.State.Playback==PlaybackState.AllStreamsFailed&&service.Status.StartedSessions==3,"real HTTP failure budget");
    await host.DispatchAsync(at+60000,new Tick());await host.FlushAsync();Checks.Assert(service.Status.StartedSessions==3,"implicit retry after failure");
    await host.DispatchAsync(at+60001,new Stop());await host.FlushAsync();
});
await Check("12-private-source-fails-before-network",async()=>{
    await using var service=new AudioService(native,manifest,_=>new(new Uri("http://127.0.0.1/"),AudioFormat.Mp3));
    await service.ApplyAsync(Action(1,1,AudioActionKind.Play,"prohibited"));
    Checks.Assert(service.DrainFeedback().Single().Kind==AudioFeedbackKind.Failed&&service.Status.StartedSessions==0,"production loopback bypass");
});
await Check("13-dispose-pending-commands-and-reject-reuse",async()=>{
    var service=Service();var tasks=new List<Task>();
    for(int i=1;i<=100;i++)tasks.Add(service.ApplyAsync(Action(i,i,AudioActionKind.Play,"/stream/mp3")));
    await service.DisposeAsync();await Task.WhenAll(tasks);
    Checks.Assert(service.Status.ActiveGeneration is null&&service.Status.StartedSessions==service.Status.RetiredSessions,"queued dispose resources");
    bool rejected=false;try{service.ApplyAsync(Action(101,101,AudioActionKind.Play,"/stream/mp3")).GetAwaiter().GetResult();}catch(ObjectDisposedException){rejected=true;}
    Checks.Assert(rejected,"disposed service reused");await service.DisposeAsync();
});
await Check("14-body-stall-times-out-without-retry-in-service",async()=>{
    // Body read has a 10s deadline; audio watchdog is an independent 15s upper bound.
    await using var service=Service(_=>new(new Uri(origin,"/body-stall"),AudioFormat.Mp3));
    await service.ApplyAsync(Action(1,1,AudioActionKind.Play,"stall"));
    var watch=Stopwatch.StartNew();AudioFeedback? failed=null;
    await Checks.Until(()=>{failed=service.DrainFeedback().FirstOrDefault(f=>f.Kind==AudioFeedbackKind.Failed);return Task.FromResult(failed is not null);},18);
    Checks.Assert(failed is not null&&service.Status.StartedSessions==1,"service retried internally");
    evidence.Add(new{noPcmTimeoutMilliseconds=watch.Elapsed.TotalMilliseconds});
});
await Check("15-stale-actions-preserve-current-feedback",async()=>{
    await using var service=Service();await service.ApplyAsync(Action(1,2,AudioActionKind.Play,"/stream/mp3"));
    await Checks.Until(()=>Task.FromResult(service.Capture is {Frames:>0}));
    await service.ApplyAsync(Action(2,1,AudioActionKind.Cancel));
    await service.ApplyAsync(Action(3,1,AudioActionKind.Play,"/tone/high"));
    await service.ApplyAsync(Action(4,1,AudioActionKind.Stop));
    Checks.Assert(service.DrainFeedback().Single().Generation==2&&service.Capture!.Generation==2&&service.Status.StartedSessions==1,"stale actions affected latest session");
    bool rejected=false;try{await service.ApplyAsync(Action(4,3,AudioActionKind.Play,"/tone/high"));}catch(ArgumentException){rejected=true;}
    Checks.Assert(rejected,"out-of-order action admitted");
});
await Check("16-only-verified-native-modules-loaded",async()=>{
    await using var service=Service();await service.ApplyAsync(Action(1,1,AudioActionKind.Play,"/stream/mp3"));
    await Checks.Until(()=>Task.FromResult(service.Capture is {Frames:>0}));
    var directory=Path.GetFullPath(native)+Path.DirectorySeparatorChar;
    var loaded=Process.GetCurrentProcess().Modules.Cast<ProcessModule>().Where(m=>m.ModuleName is "libvlc.dll" or "libvlccore.dll"||m.ModuleName.EndsWith("_plugin.dll",StringComparison.OrdinalIgnoreCase)).ToArray();
    Checks.Assert(loaded.Length>=2&&loaded.All(m=>Path.GetFullPath(m.FileName).StartsWith(directory,StringComparison.OrdinalIgnoreCase)),"external VLC module loaded");
    evidence.Add(new{loadedNativeFiles=loaded.Select(m=>Path.GetRelativePath(native,m.FileName).Replace('\\','/')).Order().ToArray()});
});
await Check("17-queue-pressure-fails-closed",async()=>{
    using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
    await using var service=Service(_=>{entered.Set();release.Wait();return new(new Uri(origin,"/stream/mp3"),AudioFormat.Mp3);});
    var pending=new List<Task>{service.ApplyAsync(Action(1,1,AudioActionKind.Play,"blocked-resolver"))};
    try {
        Checks.Assert(entered.Wait(TimeSpan.FromSeconds(5)),"resolver not entered");
        for(int i=2;i<=257;i++)pending.Add(service.ApplyAsync(Action(i,i,AudioActionKind.Play,"queued")));
        bool rejected=false;try{await service.ApplyAsync(Action(258,258,AudioActionKind.Stop));}catch(InvalidOperationException){rejected=true;}
        Checks.Assert(rejected,"unbounded queue");
    } finally {release.Set();}
    await Task.WhenAll(pending);await service.FlushAsync();
    Checks.Assert(service.Capture is null&&service.Status.ActiveGeneration is null&&service.Status.StartedSessions==0,"queue overflow started stale PCM");
});
File.WriteAllText(Path.Combine(lab,filter is null?"audio-results.json":"audio-results.partial.json"),JsonSerializer.Serialize(new{passed=true,partial=filter is not null,scenarios=checks.Count,checks,evidence,realDecodedPcm=true,audioDeviceUsed=false,liveGame=false},new JsonSerializerOptions{WriteIndented=true})+"\n");
Console.WriteLine("ALL AUDIO CHECKS PASSED");
}
catch(Exception error){Console.Error.WriteLine(error);Environment.ExitCode=1;}

static class Checks
{
    public static void Assert(bool value,string message){if(!value)throw new Exception(message);}
    public static async Task Until(Func<Task<bool>> condition,int seconds=15){var watch=Stopwatch.StartNew();while(!await condition()){if(watch.Elapsed.TotalSeconds>seconds)throw new Exception("Condition timeout");await Task.Delay(30);}}
}
