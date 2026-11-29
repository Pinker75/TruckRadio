using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Data;
using TruckRadio.Desktop;

internal static partial class Program
{
    private static void SaveNew(string name,object value)
    {
        using var output=new FileStream(Path.Combine(lab,name),FileMode.CreateNew,FileAccess.Write);
        JsonSerializer.Serialize(output,value,new JsonSerializerOptions {WriteIndented=true});
    }
    private static async Task AudioDiagnosticsSilent(Uri origin)
    {
        await PilotChecks();
        await AutoRecoveryWindowChecks(origin);
        await SettingsChecks();
        await AutoFormatChecks(origin);
        await PlaybackControlChecks(origin);
        const string marker="DO_NOT_PERSIST_THIS_TEST_VALUE";
        var contaminated=new InvalidOperationException("https://example.invalid/radio?token="+marker);
        foreach(var (stage,exception,expected) in new (string,Exception,string)[] {
            ("output-open",new WaveOutputException(4,"open"),"MMRESULT_4"),
            ("decoder-init",new TypeInitializationException("NativeAudio",new DllNotFoundException(marker)),"NATIVE_DLL_MISSING"),
            ("transport",new HttpRequestException(marker,null,HttpStatusCode.NotFound),"HTTP_404"),
            ("ui-command",contaminated,"InvalidOperationException")
        }) {
            var fault=AudioFailure.Capture(0,stage,exception);
            Assert(fault.Code==expected,"precise safe code for "+stage);
            var vm=LabModel(root,p=>LabSession(p,_=>throw new AudioOperationException(fault,exception)));
            await vm.InitializeAsync();Assert(vm.Ready,"failure fixture initializes catalog");
            vm.Selected=vm.Visible[0];vm.TuneCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(vm.Error.Contains(expected)&&!vm.Error.Contains("проверьте географию"),"specific error shown for "+stage);
            Assert(vm.Current?.Playback==PlaybackState.Stopped&&!vm.Busy,"failed action stops and releases UI for "+stage);
            var text=File.ReadAllText(vm.ErrorLogPath!);
            Assert(!text.Contains(marker)&&!text.Contains("https://")&&text.Contains(stage),"log excludes arbitrary message and URL for "+stage);
            await vm.CloseAsync();
        }
        var j1=new AudioFailureJournal(Path.Combine(lab,"journals"));var j2=new AudioFailureJournal(Path.Combine(lab,"journals"));
        var record=AudioFailure.Capture(3,"transport",contaminated);
        for(int i=0;i<70;i++)j1.Record(record);j2.Record(record);
        Assert(j1.FilePath!=j2.FilePath&&File.ReadAllLines(j1.FilePath!).Length==64,"journals unique and bounded to 64 failures");
        Assert(!RunDiagnostics.AudioBlocked,"normal audio is not disabled by startup-only diagnostics");
        // A loud station can overlap the original transition noise at 5% master gain.
        // A 5.1% combined-peak gate would reject this legitimate transition.
        var envelopeMixer=new ReceptionMixer();envelopeMixer.BeginSwitch(1,.05);
        var loudPcm=Enumerable.Repeat((short)32767,960).ToArray();var envelopeBlock=new float[960];double envelopePeak=0;
        for(int i=0;i<500;i++) {
            envelopeMixer.TakeReplacement();
            if(envelopeMixer.State.SourceGeneration==1)envelopeMixer.Feed(1,loudPcm);
            envelopeMixer.Render(envelopeBlock);
            foreach(float sample in envelopeBlock)envelopePeak=Math.Max(envelopePeak,Math.Abs(sample));
        }
        Assert(envelopePeak>.051&&envelopePeak<=.100001,"5 percent radio and transition noise have a combined peak bound of 10 percent");
        SaveNew("transition-peak-results.json",new {appGain=.05,combinedPeak=envelopePeak,combinedBound=.1,audioDeviceUsed=false,publicStreams=false});
        int unexpectedFactory=0;
        var hlsVm=LabModel(root,p=>LabSession(p,_=> {unexpectedFactory++;return new FakePlayer();}));
        await hlsVm.InitializeAsync();
        hlsVm.Format=AudioFormat.Mp3;await Until(()=>!hlsVm.Busy);
        hlsVm.Selected=hlsVm.Visible.First(s=>s.Entry.Address is {} address&&new Uri(address).AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase));
        hlsVm.TuneCommand.Execute(null);await Until(()=>!hlsVm.Busy);
        Assert(hlsVm.Error.Contains("HLS_MODE_REQUIRED")&&unexpectedFactory==0,"HLS and MP3 mismatch reported before opening an audio device");
        Assert(hlsVm.Format==AudioFormat.Mp3,"HLS segment format not guessed or changed automatically");await hlsVm.CloseAsync();

        // These adapters never open a physical device; all real network traffic stays on this fixture origin.
        var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
        var pacedSink=new PacedDiagnosticSink();
        var initialization=Stopwatch.StartNew();
        await using(var delayed=new MixedAudioPlayer(native,manifest,_=>new(new Uri(origin,"/tone/low"),AudioFormat.Mp3),origin,pacedSink,
            ()=>Thread.Sleep(500))) {
            long initializationMilliseconds=initialization.ElapsedMilliseconds;
            Assert(initializationMilliseconds>=500,"controlled cold initialization exceeds the 200 ms output queue capacity");
            await delayed.ApplyAsync(new(1,0,1,AudioActionKind.Play,"tone",null,null,null,.05));
            await Task.Delay(120);
            Assert(delayed.LastFailure is null&&pacedSink.Writes>0,"delayed initialization starts rendering without overflowing a bounded silent queue");
            Assert(delayed.MixedCapture.Frames<9600,"initialization time is excluded from rendered playback frames");
            Assert(pacedSink.MaximumPending<20,"clock does not burst beyond the unchanged 20-buffer queue limit");
            await delayed.ApplyAsync(new(2,0,1,AudioActionKind.Stop,null,null,null,null));
            var written=pacedSink.Writes;await Task.Delay(40);
            Assert(pacedSink.Writes==written&&!delayed.MixedCapture.Mixer.Running,"delayed-start Stop prevents further output");
            SaveNew("clock-results.json",new {initializationMilliseconds,
                frames=delayed.MixedCapture.Frames,pacedSink.Writes,pacedSink.MaximumPending,queueLimit=20,audioDeviceUsed=false});
        }
        var brokenSink=new DiagnosticSink {Fail=true};
        await using(var mixed=new MixedAudioPlayer(native,manifest,_=>new(new Uri(origin,"/tone/low"),AudioFormat.Mp3),origin,brokenSink)) {
            await mixed.ApplyAsync(new(1,0,1,AudioActionKind.Play,"tone",null,null,null,.05));
            await Until(()=>mixed.LastFailure is not null&&!mixed.MixedCapture.Mixer.Running);
            Assert(mixed.LastFailure!.Stage=="output-write"&&!mixed.MixedCapture.Mixer.Running,"asynchronous output failure has its own stage and stops mixer");
        }
        await using(var decoder=new AudioService(native,manifest,_=>new(new Uri(origin,"/definitely-missing"),AudioFormat.Mp3),origin)) {
            await decoder.ApplyAsync(new(1,0,1,AudioActionKind.Play,"missing",null,null,null,.05));
            await Until(()=>decoder.LastFailure?.Stage=="transport");
            Assert(decoder.LastFailure!.Code=="HTTP_404","real fixture HTTP status retained without URL");
        }
        var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
        MixedAudioPlayer? observed=null;
        var networkVm=LabModel(root,p=>LabSession(p,_=>observed=new MixedAudioPlayer(native,manifest,
            _=>new(new Uri(origin,"/definitely-missing"),AudioFormat.Mp3),origin)));
        await networkVm.InitializeAsync();networkVm.Selected=networkVm.Visible[0];networkVm.TuneCommand.Execute(null);await Until(()=>!networkVm.Busy);
        var watch=Stopwatch.StartNew();
        while(!networkVm.Error.Contains("HTTP_404")&&watch.Elapsed.TotalSeconds<8) {await networkVm.TickAsync();await Task.Delay(30);}
        Assert(networkVm.Error.Contains("HTTP_404")&&networkVm.Error.Contains("радиопоток"),"asynchronous transport failure reaches WPF error message");
        await networkVm.CloseAsync();Assert(observed!.Status.ActiveGeneration is null,"failed transport closes decoder");
        SaveNew("silent-results.json",new {passed=true,checks,audioDeviceUsed=false,publicStreams=false});
    }
    private static async Task AudioDiagnosticsOutput(Uri origin)
    {
        var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
        var row=package.Stations.First(s=>s.Playable);
        var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
        WaveOutPcmOutput? output=null;MixedAudioPlayer? player=null;
        var vm=LabModel(root,p=>LabSession(p,_=> {
            output=new WaveOutPcmOutput();
            try {return player=new MixedAudioPlayer(native,manifest,_=>new(new Uri(origin,"/tone/low"),AudioFormat.Mp3),origin,output);}
            catch {output.Dispose();throw;}
        }));
        await vm.InitializeAsync();vm.Selected=vm.Visible.First(s=>s.Entry.Id==row.Id);
        var watch=Stopwatch.StartNew();
        try {
            vm.TuneCommand.Execute(null);await Until(()=>!vm.Busy);
            while(watch.Elapsed.TotalSeconds<6.0) {
                await vm.TickAsync();
                if(vm.Error.Length>0)throw new InvalidOperationException("Physical output diagnostic failed; read the safe audio error journal");
                await Task.Delay(20);
            }
            Assert(player?.Capture is {Frames:>1000} pcm&&Math.Abs(pcm.FrequencyHz-440)<35,"real WPF command decodes controlled 440 Hz tone");
            Assert(player!.MixedCapture.Peak>0&&player.MixedCapture.Peak<=.051,"physical trial uses app volume 5 percent");
            var before=output!.Status;
            vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);await Task.Delay(300);
            Assert(output.Status.PendingBuffers==0&&player.Status.ActiveGeneration is null&&!player.MixedCapture.Mixer.Running,"WPF Stop clears physical output and decoder");
            long submitted=output.Status.SubmittedBuffers;await Task.Delay(200);
            Assert(output.Status.SubmittedBuffers==submitted,"no new physical buffers after Stop");
            await vm.CloseAsync();
            Assert(output.Status.Closed,"WPF close releases physical device");
            SaveNew("output-results.json",new {passed=true,checks,audioDeviceUsed=true,appVolume=.05,seconds=watch.Elapsed.TotalSeconds,
                pcm=player.Capture,mixed=player.MixedCapture,beforeStop=before,afterClose=output.Status,humanListening="unconfirmed",
                publicStreams=false,systemVolumeChanged=false,systemRoutingChanged=false});
        } finally {await vm.CloseAsync();}
    }
    private static async Task AudioDiagnosticsPureTone()
    {
        // Device isolation only: deterministic sine bypasses decoder and reception noise.
        // Production playback and its envelopes are unchanged.
        const int rate=48000,totalFrames=rate*10;
        const double gain=.05,frequency=440;
        using var output=new WaveOutPcmOutput();
        var watch=Stopwatch.StartNew();
        var block=new float[960];int frame=0,crossings=0;double peak=0,squares=0,previous=0;
        try {
            while(frame<totalFrames) {
                long target=Math.Min(totalFrames,(long)(watch.Elapsed.TotalSeconds*rate));
                if(frame+480>target) {await Task.Delay(2);continue;}
                for(int i=0;i<480;i++) {
                    int position=frame+i;
                    double envelope=Math.Min(1,Math.Min(position,(totalFrames-1)-position)/960.0);
                    double sample=gain*envelope*Math.Sin(2*Math.PI*frequency*position/rate);
                    block[i*2]=block[i*2+1]=(float)sample;
                    if(previous<=0&&sample>0)crossings++;
                    previous=sample;peak=Math.Max(peak,Math.Abs(sample));squares+=sample*sample;
                }
                output.Write(block);frame+=480;
            }
            var before=output.Status;output.Reset();
            long submitted=output.Status.SubmittedBuffers;await Task.Delay(250);
            Assert(frame==totalFrames&&Math.Abs(crossings/10.0-frequency)<1,"ten seconds of generated 440 Hz pure tone");
            Assert(peak<=gain&&peak>.049,"pure tone peak limited to 5 percent with short edge ramps");
            Assert(output.Status.PendingBuffers==0&&output.Status.SubmittedBuffers==submitted,"automatic Stop empties queue and no further buffers arrive");
            output.Dispose();Assert(output.Status.Closed,"pure tone device is closed");
            SaveNew("tone-results.json",new {passed=true,checks,audioDeviceUsed=true,seconds=10,elapsedSeconds=watch.Elapsed.TotalSeconds,
                frequencyHz=crossings/10.0,appGain=gain,peak,rms=Math.Sqrt(squares/totalFrames),beforeStop=before,afterClose=output.Status,
                decoderUsed=false,receptionMixerUsed=false,transitionNoise=false,humanListening="unconfirmed",
                publicStreams=false,systemVolumeChanged=false,systemRoutingChanged=false});
        } finally {output.Reset();}
    }
    private sealed class PacedDiagnosticSink:IPcmOutput
    {
        private readonly Stopwatch elapsed=new();
        private int submitted;
        public int Writes,MaximumPending;
        public void Write(ReadOnlySpan<float> samples)
        {
            if(!elapsed.IsRunning)elapsed.Start();
            int pending=Math.Max(0,submitted-(int)(elapsed.Elapsed.TotalMilliseconds/10));
            if(pending>=20)throw new InvalidOperationException("Silent output queue limit");
            MaximumPending=Math.Max(MaximumPending,pending+1);
            submitted++;Writes++;
        }
        public void Reset() {submitted=0;elapsed.Reset();}
        public void Dispose() { }
    }
    private sealed class DiagnosticSink:IPcmOutput
    {
        public bool Fail;
        public void Write(ReadOnlySpan<float> samples) {if(Fail)throw new InvalidOperationException("Synthetic sink failure");}
        public void Reset() { }
        public void Dispose() { }
    }
}
