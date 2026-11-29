using System.Diagnostics;
using TruckRadio.Application;

namespace TruckRadio.Audio;

public sealed record MixedPcmSnapshot(long Generation,long Frames,long NonzeroSamples,double Rms,
    double Peak,long ClippedSamples,MixerState Mixer);

/// <summary>Real decoder and sample-clock mixer; hardware output requires an explicit owned sink.</summary>
public sealed class MixedAudioPlayer : IBatchedAudioPlayer, IAudioDiagnosticSource
{
    private readonly object gate=new();
    private readonly ReceptionMixer mixer;
    private readonly OriginalRadioNoise? originalNoise;
    private readonly AudioService decoder;
    private readonly Func<string,AudioSource?> resolve;
    private readonly IPcmOutput? output;
    private readonly CancellationTokenSource cancellation=new();
    private readonly Stopwatch clock=new();
    private readonly Task rendering;
    private readonly List<Task> pending=new();
    private readonly Queue<AudioFeedback> localFeedback=new();
    private long order,nativeOrder,latest=-1,frames,nonzero,clipped;
    private double squares,peak;
    private string? station;
    private bool disposed,faulted;
    private Task? disposal;
    private AudioFailure? lastFailure;
    public AudioFailure? LastFailure {get {lock(gate)return lastFailure??decoder.LastFailure;}}
    public MixedAudioPlayer(string nativeDirectory,string manifest,Func<string,AudioSource?> resolve)
        :this(nativeDirectory,manifest,resolve,(Uri?)null,null) { }
    public MixedAudioPlayer(string nativeDirectory,string manifest,Func<string,AudioSource?> resolve,IPcmOutput output)
        :this(nativeDirectory,manifest,resolve,null,output) { }
    public MixedAudioPlayer(string nativeDirectory,string manifest,Func<string,AudioSource?> resolve,IPcmOutput output,OriginalRadioNoise originalNoise)
        :this(nativeDirectory,manifest,resolve,null,output,originalNoise:originalNoise) { }
    internal MixedAudioPlayer(string nativeDirectory,string manifest,Func<string,AudioSource?> resolve,Uri? labOrigin,IPcmOutput? output=null,Action? initializationDelay=null,OriginalRadioNoise? originalNoise=null)
    {
        this.resolve=resolve;this.output=output;this.originalNoise=originalNoise;mixer=new(originalNoise:originalNoise);
        try {
            decoder=new(nativeDirectory,manifest,resolve,labOrigin,Feed);
            initializationDelay?.Invoke(); // Internal test seam; production does not supply a delay.
            rendering=Task.Run(Render);
        }catch {originalNoise?.Dispose();throw;}
    }
    private void Feed(long generation,ReadOnlySpan<short> samples)
    {
        lock(gate)if(!disposed)mixer.Feed(generation,samples);
    }
    public Task ApplyAsync(AudioAction action)=>ApplyBatchAsync([action]);
    public Task ApplyBatchAsync(IReadOnlyList<AudioAction> actions)
    {
        lock(gate) {
            ObjectDisposedException.ThrowIf(disposed,this);
            if(faulted&&actions.Any(a=>a.Kind==AudioActionKind.Play))throw new InvalidOperationException("Recreate the failed mixer before playback");
            long previous=order;
            foreach(var action in actions) {
                if(action.Order<=previous||action.Generation<0||!Enum.IsDefined(action.Kind)||!double.IsFinite(action.MasterVolume)||action.MasterVolume<0||action.MasterVolume>1)
                    throw new ArgumentException("Invalid or unordered mixed audio action");
                previous=action.Order;
            }
            order=previous;
            for(int i=0;i<actions.Count;i++) {
                var action=actions[i];if(action.Generation<latest)continue;
                switch(action.Kind) {
                    case AudioActionKind.Play:
                        if(action.Generation<=latest)break;
                        latest=action.Generation;station=action.StationId;frames=nonzero=clipped=0;squares=peak=0;lastFailure=null;
                        localFeedback.Clear();
                        bool source=false;
                        try {source=station is not null&&resolve(station) is not null;}catch(Exception){ }
                        mixer.BeginSwitch(latest,action.MasterVolume,source,action.Levels);
                        if(!source) {
                            Stop(latest);
                            localFeedback.Enqueue(new(latest,AudioFeedbackKind.Failed));
                        }
                        break;
                    case AudioActionKind.Cancel:
                        // A single coordinator decision emits Cancel(old) followed by Play(new).
                        // Only that atomic batch is a normal switch with a deliberate old-source fade.
                        if(actions.Skip(i+1).Any(a=>a.Kind==AudioActionKind.Play&&a.Generation>action.Generation)) {
                            // Preserve an audible old-source fade, but cancel a pending
                            // source/detection immediately when there is no PCM to fade.
                            if(!mixer.State.SourceReady)pending.Add(decoder.ApplyAsync(new(++nativeOrder,0,action.Generation,AudioActionKind.Cancel,null,null,null,null)));
                            break;
                        }
                        Stop(action.Generation);break;
                    case AudioActionKind.Stop: Stop(action.Generation);break;
                    case AudioActionKind.Reception:
                        if(action.Generation==latest)mixer.Reception(action.Levels,action.MasterVolume);
                        break;
                    case AudioActionKind.Volume:
                        if(action.Generation==latest)mixer.SetVolume(action.MasterVolume);
                        break;
                }
            }
            ObserveTasks();return Task.CompletedTask;
        }
    }
    private void Stop(long generation)
    {
        latest=Math.Max(latest,generation);station=null;localFeedback.Clear();mixer.Stop(latest);
        try {output?.Reset();}
        finally {pending.Add(decoder.ApplyAsync(new(++nativeOrder,0,latest,AudioActionKind.Stop,null,null,null,null)));}
    }
    public void SetNoiseEnabled(bool enabled)
    {
        lock(gate) {ObjectDisposedException.ThrowIf(disposed,this);mixer.SetNoiseEnabled(enabled);}
    }
    private void ObserveTasks()
    {
        for(int i=pending.Count-1;i>=0;i--)if(pending[i].IsCompleted) {pending[i].GetAwaiter().GetResult();pending.RemoveAt(i);}
    }
    private async Task Render()
    {
        // Native initialization and task scheduling are not elapsed playback time.
        clock.Start();
        long clockOffset=0;
        var block=new float[960];
        try {
            using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(10));
            while(await timer.WaitForNextTickAsync(cancellation.Token)) {
                long target=(long)(clock.Elapsed.TotalSeconds*ReceptionMixer.SampleRate)-clockOffset;
                lock(gate) {
                    // A scheduling/driver pause is silence, not PCM owed to the device.
                    // Rebase delays over 100 ms instead of bursting beyond its 200 ms queue.
                    // Preserve every rendered sample and the sample-based transition curves.
                    long lag=target-mixer.State.Frame;
                    if(lag>4800) {clockOffset+=lag-480;target=mixer.State.Frame+480;}
                }
                while(true) {
                    // Wait outside the mixer lock so Stop/suspend/dispose can interrupt it.
                    await WaitForOutputCapacity();
                    lock(gate) {
                        if(disposed)return;
                        if(mixer.State.Frame+480>target)break;
                        if(mixer.TakeReplacement() is long generation&&generation==latest&&station is not null)
                            pending.Add(decoder.ApplyAsync(new(++nativeOrder,0,generation,AudioActionKind.Play,station,null,null,null)));
                        bool capture=mixer.State.Running;
                        mixer.Render(block);
                        if(capture) {
                            try {output?.Write(block);}
                            catch(Exception error) {lastFailure=AudioFailure.Capture(latest,"output-write",error);throw;}
                            frames+=480;
                            foreach(float sample in block) {if(sample!=0)nonzero++;squares+=sample*sample;peak=Math.Max(peak,Math.Abs(sample));if(Math.Abs(sample)>=1)clipped++;}
                        }
                        ObserveTasks();
                    }
                }
            }
        }catch(OperationCanceledException) { }
        catch(Exception error) {
            lock(gate) {if(!disposed){
                lastFailure??=AudioFailure.Capture(latest,"mixer",error);
                faulted=true;mixer.Stop(latest);localFeedback.Clear();localFeedback.Enqueue(new(latest,AudioFeedbackKind.Failed));
                try {output?.Reset();}catch(Exception) { } // Preserve terminal feedback even if the device failed.
                try {pending.Add(decoder.ApplyAsync(new(++nativeOrder,0,latest,AudioActionKind.Stop,null,null,null,null)));}
                catch(InvalidOperationException) { } // decoder queue overflow itself fails closed
            }}
            // Background errors are surfaced as terminal feedback, never unobserved timer exceptions.
        }
    }
    private async Task WaitForOutputCapacity()
    {
        if(output is not IBufferedPcmOutput buffered)return;
        long generation;
        lock(gate) {if(disposed||!mixer.State.Running)return;generation=latest;}
        var waiting=Stopwatch.StartNew();
        try {
            while(true) {
                lock(gate) {if(disposed||!mixer.State.Running||latest!=generation)return;}
                if(buffered.CanWrite)return;
                if(waiting.ElapsedMilliseconds>=1000)throw new OutputStalledException();
                await Task.Delay(5,cancellation.Token);
            }
        } catch(OperationCanceledException) when(cancellation.IsCancellationRequested) {throw;}
        catch(Exception error) {
            lock(gate)lastFailure=AudioFailure.Capture(generation,"output-write",error);
            throw;
        }
    }
    public IReadOnlyList<AudioFeedback> DrainFeedback()
    {
        lock(gate) {
            var result=localFeedback.ToList();localFeedback.Clear();
            foreach(var item in decoder.DrainFeedback())if(item.Generation==latest) {
                result.Add(item);
                if(item.Kind==AudioFeedbackKind.Failed){mixer.Stop(latest);output?.Reset();}
            }
            if(!disposed&&mixer.State.Running)result.Add(new(latest,AudioFeedbackKind.Volume,mixer.State.RadioGain));
            return result;
        }
    }
    public async Task FlushAsync()
    {
        Task[] tasks;lock(gate)tasks=pending.ToArray();
        await Task.WhenAll(tasks);await decoder.FlushAsync();
        lock(gate)ObserveTasks();
        // Flush applies currently due work. It does not fast-forward a 2/4.2-second transition.
    }
    public AudioStatus Status {get {lock(gate)return decoder.Status with {LatestGeneration=latest,ReceptionDeferredToMixer=false};}}
    public PcmSnapshot? Capture=>decoder.Capture;
    public MixedPcmSnapshot MixedCapture {get {lock(gate)return new(latest,frames,nonzero,frames==0?0:Math.Sqrt(squares/(frames*2)),peak,clipped,mixer.State);}}
    public ValueTask DisposeAsync()
    {
        lock(gate) {
            if(disposal is not null)return new(disposal);
            disposed=true;mixer.Stop(latest);cancellation.Cancel();
            disposal=DisposeCore();return new(disposal);
        }
    }
    private async Task DisposeCore()
    {
        try {output?.Reset();}
        finally {
            try {
                await rendering;await decoder.DisposeAsync();
                Task[] tasks;lock(gate)tasks=pending.ToArray();await Task.WhenAll(tasks);
            }
            finally {try {output?.Dispose();}finally {try {originalNoise?.Dispose();}finally {cancellation.Dispose();}}}
        }
    }
}
