using System.Diagnostics;
using System.Text.Json;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Domain;

var root=Path.GetFullPath(args[0]);var origin=new Uri(args[1]);var lab=args.Length>2?Path.GetFullPath(args[2]):Path.Combine(root,"lab/stage4b");
var checks=new List<object>();var evidence=new List<object>();
void Check(string name,Action action){action();checks.Add(new{name,passed=true});Console.WriteLine("PASS "+name);}
async Task Live(string name,Func<Task> action){await action();checks.Add(new{name,passed=true});Console.WriteLine("PASS "+name);}
try
{
Check("01-original-js-envelope-oracle",()=>{
    using var oracle=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(lab,"upstream-transition-oracle.json")));
    var m=Warm();m.BeginSwitch(2,.8);long start=m.State.Frame;
    foreach(var row in oracle.RootElement.GetProperty("rows").EnumerateArray()) {
        long target=start+row.GetProperty("atMs").GetInt64()*48;Advance(m,target-m.State.Frame);
        var state=m.State;
        Near(state.RadioGain,row.GetProperty("radio").GetDouble(),1e-12,"original player envelope");
        Near(state.TransitionNoiseGain,row.GetProperty("transitionNoise").GetDouble(),1e-12,"original transition noise envelope");
        Near(state.GeographicNoiseGain,row.GetProperty("geographicNoise").GetDouble(),1e-12,"original geographic noise");
        Assert(!state.Transitioning==row.GetProperty("geographyEnabled").GetBoolean(),"original restoration timing");
    }
    Assert(oracle.RootElement.GetProperty("replacementTimes")[0].GetInt32()==2000,"source replacement clock");
});
Check("02-source-replacement-and-no-double-station",()=>{
    var m=Warm();Assert(m.Feed(1,Tone(440,100)) ,"initial source");m.BeginSwitch(2,1);
    Assert(!m.Feed(2,Tone(880,100)),"new source before fade end");Advance(m,2000*48-1);
    Assert(m.State.SourceGeneration==1&&m.TakeReplacement() is null,"early replace");Advance(m,1);
    Assert(m.State.RadioGain==0&&m.State.SourceGeneration==2&&m.TakeReplacement()==2&&m.TakeReplacement() is null,"replace once at 2s");
    Assert(!m.Feed(1,Tone(440,10))&&m.Feed(2,Tone(880,10)),"old source after replace");
    Assert(m.State.RejectedSourceBlocks==2,"source identity gate");
});
ReceptionProfileChecks.Run(Check);
Check("04-clear-reception-and-noise-disabled",()=>{
    var m=Warm();m.Reception(ReceptionCalculator.Evaluate(0,.3,1,.1),.3);
    Near(m.State.RadioGain,.3,1e-15,"clear direct volume");Assert(m.State.GeographicNoiseGain==0,"clear noise");
    m.SetNoiseEnabled(false);m.Reception(ReceptionCalculator.Evaluate(100,.3,.3,.9),.3);
    Near(m.State.RadioGain,.3,1e-15,"disabled noise leaves p");Assert(m.State.GeographicNoiseGain==0,"noise disabled");
});
Check("05-procedural-white-noise-statistics-and-provenance",()=>{
    var a=Warm(23);var b=Warm(23);a.Reception(new(.7,0,0),1);b.Reception(new(.7,0,0),1);
    var x=new float[96000];var y=new float[x.Length];a.Render(x);b.Render(y);
    Assert(x.SequenceEqual(y),"reproducible noise seed");
    var mean=x.Average(v=>(double)v);var rms=Math.Sqrt(x.Average(v=>(double)v*v));double adjacent=0;
    for(int i=1;i<x.Length;i++)adjacent+=x[i]*x[i-1];adjacent/=x.Length-1;
    Assert(Math.Abs(mean)<.01&&Math.Abs(rms-.7/Math.Sqrt(3))<.01&&Math.Abs(adjacent)<.01,"synthetic white noise at original gain");
    evidence.Add(new{proceduralNoise=true,seed=23,mean,rms,adjacentCorrelationProduct=adjacent,noExternalAudioAsset=true});
});
Check("06-mixes-actual-samples-and-clamps-output",()=>{
    var m=Warm();var tone=Tone(440,200);Assert(m.Feed(1,tone),"feed tone");var output=new float[tone.Length];m.Render(output);
    for(int i=0;i<tone.Length;i++)Near(output[i],tone[i]/32768.0,1e-7,"actual PCM identity at q0");
    m.Reception(new(1,1,0),1);m.Feed(1,Enumerable.Repeat(short.MaxValue,96000).ToArray());m.Render(new float[2]);
    output=new float[95998];m.Render(output);Assert(output.All(v=>float.IsFinite(v)&&v>=-1&&v<=1)&&output.Any(v=>v==1),"sum saturation");
});
Check("07-stop-cancels-all-envelopes-and-rejects-late-pcm",()=>{
    foreach(int at in new[]{0,1000,1999,2000,4199,4200,4225,4250,4399,4500}) {
        var m=Warm();m.BeginSwitch(2,1);Advance(m,at*48);m.Stop(3);Assert(!m.Feed(1,Tone(440,10))&&!m.Feed(2,Tone(880,10)),"late source after Stop");
        var samples=new float[9600];m.Render(samples);Assert(samples.All(v=>v==0)&&!m.State.Running&&m.TakeReplacement() is null,"Stop revived transition");
    }
});
Check("08-interrupted-transition-rebases-current-gain",()=>{
    var m=Warm();m.BeginSwitch(2,1);Advance(m,1000*48);Near(m.State.RadioGain,.5,1e-12,"old mid fade");
    m.BeginSwitch(3,.8);Advance(m,999*48);Assert(m.State.SourceGeneration==1&&m.TakeReplacement() is null,"old timer replaced source");
    Advance(m,1001*48);Assert(m.TakeReplacement()==3&&m.State.SourceGeneration==3,"only latest replacement");
    Advance(m,2500*48);Near(m.State.RadioGain,.8,1e-12,"latest target");
});
Check("09-empty-url-zero-volume-delayed-input",()=>{
    var m=Warm();m.BeginSwitch(2,0,false);Advance(m,4500*48);
    Assert(m.State.RadioGain==0&&m.State.TransitionNoiseGain==0&&!m.State.SourceReady,"silent empty source");
    var other=Warm();other.BeginSwitch(2,.6);Advance(other,4500*48);
    Assert(!other.State.SourceReady&&other.State.RadioGain==.6,"control schedule independent of readiness");
    Assert(other.Feed(2,Tone(440,100)),"late data");var output=new float[9600];other.Render(output);Assert(output.Any(v=>v!=0),"late source remains muted");
});
Check("10-fifty-switches-no-obsolete-replacement",()=>{
    var m=Warm();for(int i=2;i<=51;i++){m.BeginSwitch(i,1);Advance(m,200*48);Assert(m.TakeReplacement() is null,"premature load");}
    Advance(m,1800*48);Assert(m.TakeReplacement()==51,"last switch only");Advance(m,2500*48);
    Assert(!m.State.Transitioning&&m.State.SourceGeneration==51,"latest transition terminal");
});
Check("11-bounded-pcm-buffer-and-invalid-controls",()=>{
    var m=Warm();m.Feed(1,new short[48000*6]);Assert(m.State.DroppedFrames==48000,"bounded two-second ring");
    Reject(()=>m.BeginSwitch(2,double.NaN));Reject(()=>m.Reception(new(2,0,0),1));Reject(()=>m.Render(new float[3]));Reject(()=>m.Feed(1,new short[3]));
});
Check("12-master-volume-outbox",()=>{
    var c=new RadioCoordinator(Map());c.Dispatch(0,new SetVolume(.2));c.Dispatch(1,new SelectManual("a"));
    Assert(c.DrainActions().Where(a=>a.Kind==AudioActionKind.Play).Single().MasterVolume==.2,"manual volume before position lost");
});
Check("12b-live-manual-volume-without-telemetry",()=>{
    var c=new RadioCoordinator(Map());c.Dispatch(0,new SelectManual("a"));c.DrainActions();
    c.Dispatch(1,new SetVolume(.25));
    var action=c.DrainActions().Single(a=>a.Kind==AudioActionKind.Volume);
    Near(action.MasterVolume,.25,0,"manual volume emitted without coordinates");
    var m=Warm();var tone=Enumerable.Repeat((short)8192,960).ToArray();
    foreach(var level in new[]{1.0,.25,0,.5}) {
        m.SetVolume(level);m.Feed(1,tone);var samples=new float[tone.Length];m.Render(samples);
        Assert(samples.All(v=>Math.Abs(v-.25*level)<1e-7),"actual PCM master scaling or unmute failed");
    }
});
Check("12c-volume-mutes-radio-and-noise-through-transition",()=>{
    foreach(int at in new[]{0,1000,2000,4199,4225,4500}) {
        var m=Warm();m.BeginSwitch(2,.2);Advance(m,at*48);
        m.SetVolume(0);m.Feed(m.State.SourceGeneration,Enumerable.Repeat((short)8192,960).ToArray());
        var samples=new float[960];m.Render(samples);Assert(samples.All(v=>v==0),"zero master leaked radio/noise");
        m.SetVolume(.4);Advance(m,Math.Max(0,4500-at)*48);
        m.Feed(2,Enumerable.Repeat((short)8192,960).ToArray());m.Render(samples);
        Assert(samples.All(v=>Math.Abs(v-.1)<1e-7),"volume restore failed during transition");
    }
    var startedMuted=new ReceptionMixer();startedMuted.BeginSwitch(1,0);Advance(startedMuted,4500*48);
    startedMuted.SetVolume(.4);startedMuted.Feed(1,Enumerable.Repeat((short)8192,960).ToArray());
    var output=new float[960];startedMuted.Render(output);Assert(output.All(v=>Math.Abs(v-.1)<1e-7),"start at zero prevented later unmute");
});

var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
MixedAudioPlayer Player()=>new(native,manifest,id=>new(new Uri(origin,id=="a"?"/tone/low":"/tone/high"),AudioFormat.Mp3),origin);
await Live("13-real-decoder-mixed-PCM-and-ordinary-switch",async()=>{
    await using var player=Player();await using var host=new AudioCoordinatorHost(new(Map()),player);var watch=Stopwatch.StartNew();
    await host.DispatchAsync(0,new SetVolume(.7));await host.DispatchAsync(1,new SelectManual("a"));
    await Until(async()=>{await host.DispatchAsync(watch.ElapsedMilliseconds+2,new Tick());return player.MixedCapture.Mixer.Frame>=4500*48&&player.MixedCapture.Mixer.SourceReady;});
    var first=player.MixedCapture;Near(first.Mixer.RadioGain,.7,1e-12,"live master gain");
    await Task.Delay(300);var later=player.MixedCapture;
    double energy=(later.Rms*later.Rms*later.Frames-first.Rms*first.Rms*first.Frames)/(later.Frames-first.Frames);
    Assert(energy>.0001&&energy<.01,"steady mixed output not decoded tone");
    var old=player.Capture!;var startFrame=later.Mixer.Frame;
    await host.DispatchAsync(watch.ElapsedMilliseconds+2,new SelectManual("b"));
    await Task.Delay(1000);Assert(player.Capture!.Generation==old.Generation&&player.MixedCapture.Mixer.RadioGain>0&&player.MixedCapture.Mixer.RadioGain<.7,"old fade not preserved");
    await Until(async()=>{await host.DispatchAsync(watch.ElapsedMilliseconds+2,new Tick());return player.MixedCapture.Mixer.Frame>=startFrame+4500*48&&player.MixedCapture.Mixer.SourceReady&&player.Capture!.Generation==host.State.Generation;});
    Assert(Math.Abs(player.Capture!.FrequencyHz-880)<35&&!player.Status.ReceptionDeferredToMixer,"latest real source");
    var beforeStop=player.MixedCapture;var stop=Stopwatch.StartNew();await host.DispatchAsync(watch.ElapsedMilliseconds+2,new Stop());var ack=stop.Elapsed.TotalMilliseconds;
    await host.FlushAsync();var stopped=player.MixedCapture;await Task.Delay(200);
    Assert(player.MixedCapture.Frames==stopped.Frames&&!player.MixedCapture.Mixer.Running&&player.Status.ActiveGeneration is null,"mixed Stop");
    evidence.Add(new{liveDecoder=true,firstSource=old,steadyEnergy=energy,latestSource=player.Capture,stopAckMilliseconds=ack,mixedBeforeStop=beforeStop,resourceStatus=player.Status});
});
await Live("14-coordinator-reception-profile-reaches-mixer",async()=>{
    await using var player=Player();await using var host=new AudioCoordinatorHost(new(Map()),player);var watch=Stopwatch.StartNew();
    await host.DispatchAsync(0,new SelectManual("a"));
    await Until(async()=>{await host.DispatchAsync(watch.ElapsedMilliseconds+1,new Tick());return !player.MixedCapture.Mixer.Transitioning&&player.MixedCapture.Mixer.SourceReady;});
    long sequence=0;
    Frames Frame(double u)=>new([new("ets2","1.61.1.9",1,"lab","s",++sequence,sequence*250,true,false,true,7500,0)],u);
    for(int i=0;i<3;i++)await host.DispatchAsync(watch.ElapsedMilliseconds+1,Frame(.99));
    await Task.Delay(1100);
    Assert(player.MixedCapture.Mixer.RadioGain is >0 and <.15,"weak profile gain reaches live mixer");
    await host.DispatchAsync(watch.ElapsedMilliseconds+1,Frame(0));await Task.Delay(1100);
    Near(player.MixedCapture.Mixer.RadioGain,0,.001,"deep fade reaches profile floor without accumulating previous gain");
    Near(player.MixedCapture.Mixer.GeographicNoiseGain,.85,1e-12,"live original q noise");
    player.SetNoiseEnabled(false);Assert(player.MixedCapture.Mixer.GeographicNoiseGain==0,"live noise toggle");
    player.SetNoiseEnabled(true);
});
await Live("15-cancel-before-load-and-dispose-transition",async()=>{
    var player=Player();await using(var host=new AudioCoordinatorHost(new(Map()),player)) {
        await host.DispatchAsync(0,new SelectManual("a"));await Task.Delay(100);
        await host.DispatchAsync(100,new Stop());await host.FlushAsync();await Task.Delay(2100);
        Assert(player.Status.StartedSessions==0&&!player.MixedCapture.Mixer.Running,"obsolete delayed load after Stop");
        await host.DispatchAsync(2201,new SelectManual("b"));
    }
    Assert(player.Status.ActiveGeneration is null,"dispose source");await player.DisposeAsync();
});
File.WriteAllText(Path.Combine(lab,"mixer-results.json"),JsonSerializer.Serialize(new{passed=true,scenarios=checks.Count,checks,evidence,audioDeviceUsed=false,proceduralNoise=true,liveGame=false},new JsonSerializerOptions{WriteIndented=true})+"\n");
}
catch(Exception error){Console.Error.WriteLine(error);Environment.ExitCode=1;}

static ReceptionMixer Warm(uint seed=17){var m=new ReceptionMixer(seed);m.BeginSwitch(1,1);Advance(m,4500*48);_ =m.TakeReplacement();return m;}
static void Advance(ReceptionMixer m,long frames){var scratch=new float[960];while(frames>0){int n=(int)Math.Min(frames,480);m.Render(scratch.AsSpan(0,n*2));frames-=n;}}
static short[] Tone(int hz,int ms){var result=new short[ms*48*2];for(int i=0;i<result.Length;i+=2)result[i]=result[i+1]=(short)(Math.Sin(Math.PI*2*hz*(i/2)/48000)*3000);return result;}
static RadioMap Map()=>new("ets2:profile:dlc",[new("c","town","r",0,0)],[new("r")],[new("a","r"),new("b","r")]);
static void Assert(bool value,string message){if(!value)throw new Exception(message);}
static void Near(double a,double b,double tolerance,string message){Assert(Math.Abs(a-b)<=tolerance,message+$": {a} vs {b}");}
static void Reject(Action action){bool rejected=false;try{action();}catch(ArgumentException){rejected=true;}Assert(rejected,"invalid mixer input accepted");}
static async Task Until(Func<Task<bool>> action){var watch=Stopwatch.StartNew();while(!await action()){if(watch.Elapsed.TotalSeconds>15)throw new Exception("Live mixer timeout");await Task.Delay(20);}}
