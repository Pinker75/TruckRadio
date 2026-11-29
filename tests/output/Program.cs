using System.Diagnostics;
using System.Text.Json;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Domain;

try {
    var root=Path.GetFullPath(args[0]);var origin=new Uri(args[1]);var lab=Path.Combine(root,"lab/stage4b-output");
    var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
    // Silent lifecycle checks precede the single physical trial.
    var fake=new ProbeOutput();
    var silent=new MixedAudioPlayer(native,manifest,_=>null,origin,fake);
    await silent.ApplyAsync(new(1,0,1,AudioActionKind.Play,"missing",null,null,null,.05));
    Assert(fake.Resets==1&&silent.DrainFeedback().Any(f=>f.Kind==AudioFeedbackKind.Failed),"missing source resets sink");
    await silent.ApplyAsync(new(2,0,2,AudioActionKind.Stop,null,null,null,null));
    Assert(fake.Resets==2,"Stop resets sink");
    await silent.DisposeAsync();await silent.DisposeAsync();Assert(fake.Disposals==1,"owned sink disposed once");
    var broken=new ProbeOutput{ThrowOnWrite=true};
    var failing=new MixedAudioPlayer(native,manifest,_=>new(new Uri(origin,"/tone/low"),AudioFormat.Mp3),origin,broken);
    await failing.ApplyAsync(new(1,0,1,AudioActionKind.Play,"a",null,null,null,.05));await Task.Delay(150);
    Assert(failing.DrainFeedback().Any(f=>f.Kind==AudioFeedbackKind.Failed)&&broken.Resets>0&&!failing.MixedCapture.Mixer.Running,"sink failure stops mixer");
    await failing.DisposeAsync();Assert(broken.Disposals==1,"failed sink disposed");
    File.WriteAllText(Path.Combine(lab,"silent-results.json"),JsonSerializer.Serialize(new{passed=true,checks=5,audioDeviceUsed=false}));
    Console.WriteLine("PASS silent lifecycle and sink failure checks");

    using var output=new WaveOutPcmOutput();
    var player=new MixedAudioPlayer(native,manifest,id=>new(new Uri(origin,id=="a"?"/tone/low":"/tone/high"),AudioFormat.Mp3),origin,output);
    await using var host=new AudioCoordinatorHost(new(new RadioMap("ets2:profile:dlc",[new("c","town","r",0,0)],[new("r")],[new("a","r"),new("b","r")])),player);
    var watch=Stopwatch.StartNew();
    await host.DispatchAsync(0,new SetVolume(.05));await host.DispatchAsync(1,new SelectManual("a"));
    async Task Pump(int ms) {var until=watch.ElapsedMilliseconds+ms;while(watch.ElapsedMilliseconds<until){await host.DispatchAsync(watch.ElapsedMilliseconds+2,new Tick());await Task.Delay(20);}}
    await Pump(5000);
    var first=player.Capture;Assert(first is not null&&Math.Abs(first.FrequencyHz-440)<35,"first decoded tone");
    Assert(player.MixedCapture.Mixer.SourceReady&&!player.MixedCapture.Mixer.Transitioning,"first source ready");
    await host.DispatchAsync(watch.ElapsedMilliseconds+2,new SelectManual("b"));await Pump(5000);
    var second=player.Capture;Assert(second is not null&&Math.Abs(second.FrequencyHz-880)<35,"second decoded tone");
    var mixed=player.MixedCapture;var before=output.Status;Assert(before.SubmittedBuffers>900&&mixed.Peak>0&&mixed.Peak<=.06,"quiet mixed output");
    var stop=Stopwatch.StartNew();await host.DispatchAsync(watch.ElapsedMilliseconds+2,new Stop());var stopMs=stop.Elapsed.TotalMilliseconds;
    await host.FlushAsync();var stopped=output.Status;await Task.Delay(300);
    Assert(output.Status.SubmittedBuffers==stopped.SubmittedBuffers&&output.Status.PendingBuffers==0&&player.Status.ActiveGeneration is null,"Stop leaves no queued or later output");
    await host.DisposeAsync();var closed=output.Status;
    Assert(closed.Closed&&closed.PendingBuffers==0&&closed.SubmittedBuffers==closed.CompletedBuffers+closed.ResetReturnedBuffers,"all submitted buffers returned and device closed");
    File.WriteAllText(Path.Combine(lab,"output-results.json"),JsonSerializer.Serialize(new{
        passed=true,audioDeviceUsed=true,appVolume=.05,durationSeconds=watch.Elapsed.TotalSeconds,
        first,second,mixed,beforeStop=before,stopMilliseconds=stopMs,afterStop=stopped,afterClose=closed,
        humanListening="pending",systemVolumeSetterUsed=false,systemRoutingSetterUsed=false,liveGame=false
    },new JsonSerializerOptions{WriteIndented=true})+"\n");
    Console.WriteLine("PASS real decoder -> mixer -> waveOut, quiet two-tone switch, Stop and close");
}
catch(Exception error){Console.Error.WriteLine(error);Environment.ExitCode=1;}
static void Assert(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
sealed class ProbeOutput:IPcmOutput {
    public int Resets,Disposals;public bool ThrowOnWrite;
    public void Write(ReadOnlySpan<float> samples){if(ThrowOnWrite)throw new InvalidOperationException("Injected sink failure");}
    public void Reset()=>Resets++;
    public void Dispose()=>Disposals++;
}
