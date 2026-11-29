using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using LibVLCSharp.Shared;
using TruckRadio.Application;

namespace TruckRadio.Audio;

/// <summary>Serialized native lifecycle with a paced PCM capture sink. No device output in 4A.</summary>
public sealed class AudioService : IAudioPlayer, IAudioDiagnosticSource
{
    private sealed record Work(AudioAction? Action,TaskCompletionSource Completion);
    private readonly object gate=new();
    private readonly Channel<Work> queue=Channel.CreateBounded<Work>(256);
    private readonly Queue<AudioFeedback> feedback=new(); // coalesced to the current session, at most two
    private readonly Func<string,AudioSource?> resolve;
    private readonly Uri? laboratoryOrigin;
    private readonly PcmTap? pcmTap;
    private readonly LibVLC engine;
    private readonly Task worker;
    private Session? current;
    private PcmSnapshot? capture;
    private long order,latest=-1,canceledThrough=-1,ignored,started,retired;
    private bool disposed;
    private Task? disposal;
    private AudioFailure? lastFailure;
    public AudioFailure? LastFailure { get { lock(gate)return lastFailure; } }

    public AudioService(string nativeDirectory,string manifest,Func<string,AudioSource?> resolve)
        :this(nativeDirectory,manifest,resolve,null) { }
    internal AudioService(string nativeDirectory,string manifest,Func<string,AudioSource?> resolve,Uri? laboratoryOrigin,PcmTap? pcmTap=null)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        if(laboratoryOrigin is not null&&(laboratoryOrigin.Scheme!="http"||laboratoryOrigin.Host!="127.0.0.1"||laboratoryOrigin.AbsolutePath!="/"))
            throw new ArgumentException("Exact loopback laboratory origin required");
        NativeAudioBundle.Initialize(nativeDirectory,manifest);
        this.resolve=resolve;this.laboratoryOrigin=laboratoryOrigin;this.pcmTap=pcmTap;
        engine=new LibVLC("--no-video","--no-osd","--no-media-library","--no-plugins-cache","--no-stats",
            "--audio-resampler=ugly","--prefetch-buffer-size=64","--prefetch-read-size=32768");
        worker=Task.Run(Run);
    }
    public Task ApplyAsync(AudioAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock(gate) {
            ObjectDisposedException.ThrowIf(disposed,this);
            if(action.Order<=order||action.Generation<0||!Enum.IsDefined(action.Kind))throw new ArgumentException("Ordered actions required");
            var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if(!queue.Writer.TryWrite(new(action,done))) {
                // Queue pressure must never leave an old station delivering PCM after a rejected
                // Stop/new selection. Fail closed; a later explicit higher generation may recover.
                latest=Math.Max(latest,action.Generation);canceledThrough=Math.Max(canceledThrough,latest);
                current?.Cancel();feedback.Clear();
                throw new InvalidOperationException("Audio command queue full; drain before submitting");
            }
            order=action.Order;
            if(action.Kind is AudioActionKind.Play or AudioActionKind.Stop or AudioActionKind.Cancel) {
                if(action.Kind==AudioActionKind.Play&&action.Generation>=latest)lastFailure=null;
                var previousLatest=latest;
                latest=Math.Max(latest,action.Generation);
                if(action.Kind is AudioActionKind.Stop or AudioActionKind.Cancel)canceledThrough=Math.Max(canceledThrough,action.Generation);
                if(current is {} session && (!Eligible(session.Generation)))session.Cancel();
                // Prior callbacks have no remaining meaning for the coordinator.
                if(action.Generation>=previousLatest)feedback.Clear();
            }
            return done.Task;
        }
    }
    public Task FlushAsync()
    {
        lock(gate) {
            ObjectDisposedException.ThrowIf(disposed,this);
            var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if(!queue.Writer.TryWrite(new(null,done)))throw new InvalidOperationException("Audio command queue full");
            return done.Task;
        }
    }
    public IReadOnlyList<AudioFeedback> DrainFeedback()
    {
        lock(gate) { var result=feedback.ToArray();feedback.Clear();return result; }
    }
    public AudioStatus Status { get { lock(gate)return new(latest,current?.Generation,ignored,started,retired,feedback.Count,true); } }
    public PcmSnapshot? Capture { get { lock(gate)return current?.Snapshot()??capture; } }
    private bool Eligible(long generation)=>!disposed&&generation==latest&&generation>canceledThrough;

    private async Task Run()
    {
        await foreach(var work in queue.Reader.ReadAllAsync()) {
            try {
                if(work.Action is {} action) {
                    if(action.Kind==AudioActionKind.Play) {
                        bool eligible;lock(gate)eligible=Eligible(action.Generation);
                        if(eligible) {
                            await Retire();
                            lock(gate)eligible=Eligible(action.Generation);
                            if(eligible)await Start(action);
                        }
                    }
                    else if(action.Kind is AudioActionKind.Cancel or AudioActionKind.Stop) {
                        bool cancel;lock(gate)cancel=current is {} s&&s.Generation<=action.Generation;
                        if(cancel)await Retire();
                    }
                    // Reception deliberately waits for the 4B mixer. Never approximate it as a fade.
                }
                bool canceled;lock(gate)canceled=current is {} active&&active.Cancelled;
                if(canceled)await Retire();
                work.Completion.TrySetResult();
            }
            catch(Exception error) {
                // A native fault must not escape via a callback or leak transport diagnostics/URLs.
                if(work.Action is {} action)Failure(action.Generation,AudioFailure.Capture(action.Generation,"audio-lifecycle",error));
                work.Completion.TrySetException(new InvalidOperationException("Audio lifecycle failed"));
            }
        }
        try { await Retire(); } finally { engine.Dispose(); }
    }
    private async Task Start(AudioAction action)
    {
        AudioSource? source;
        try {
            source=action.StationId is {} id?resolve(id):null;
            if(source is null||!Enum.IsDefined(source.Format))throw new InvalidDataException("Unknown source");
            using var policy=new ControlledHttp(laboratoryOrigin);policy.Validate(source.Address);
        }
        catch(Exception error) { Failure(action.Generation,AudioFailure.Capture(action.Generation,"source-policy",error));return; }
        var session=new Session(this,engine,action.Generation,laboratoryOrigin);
        lock(gate) {
            if(Eligible(action.Generation)) {current=session;started++;capture=null;}
            else session.Cancel();
        }
        if(session.Cancelled) { await session.DisposeAsync();return; }
        try {
            await session.StartAsync(source);
        }
        catch(Exception error) { Failure(action.Generation,AudioFailure.Capture(action.Generation,"decoder-start",error));await Retire(); }
    }
    private async Task Retire()
    {
        Session? old;
        lock(gate) { old=current;if(old is null)return;old.Cancel();capture=old.Snapshot();current=null; }
        await old.DisposeAsync();
        lock(gate)retired++;
    }
    private void Failure(long generation,AudioFailure? cause=null)
    {
        lock(gate) {
            if(!Eligible(generation)) {ignored++;return;}
            if(lastFailure is null||lastFailure.Generation!=generation||cause?.Stage=="transport")
                lastFailure=cause??AudioFailure.Capture(generation,"decoder");
            if(current is {} session&&session.Generation==generation) {
                if(session.Failed)return;
                session.Failed=true;session.Cancel();
            }
            // Only one terminal feedback retained; no callbacks from other generations.
            if(!feedback.Any(f=>f.Generation==generation&&f.Kind==AudioFeedbackKind.Failed))
                feedback.Enqueue(new(generation,AudioFeedbackKind.Failed));
        }
    }
    private void Observe(Session session,short[] samples,int count,uint frames)
    {
        lock(gate) {
            if(!Eligible(session.Generation)||current!=session||session.Cancelled) {ignored++;return;}
            session.Observe(samples,count,frames);
            if(!session.SignaledPlaying) {
                session.SignaledPlaying=true;feedback.Enqueue(new(session.Generation,AudioFeedbackKind.Playing));
            }
        }
        // Never call another layer with the decoder gate held. The mixer rechecks its source token.
        pcmTap?.Invoke(session.Generation,samples.AsSpan(0,count));
    }
    public ValueTask DisposeAsync()
    {
        lock(gate) {
            if(disposal is not null)return new(disposal);
            disposed=true;current?.Cancel();feedback.Clear();queue.Writer.TryComplete();
            disposal=worker;return new(disposal);
        }
    }

    private sealed class Session : IAsyncDisposable
    {
        private readonly AudioService owner;
        private readonly MediaPlayer player;
        private readonly ControlledInput input;
        private readonly CancellationTokenSource cancellation=new();
        private readonly Stopwatch clock=Stopwatch.StartNew();
        private Media? media;
        private Task? watchdog;
        private Task? transportMonitor;
        private long pacedFrames,paceStart,frames,nonzero,callbacks,crossings,sampleFrames;
        private double first=-1,last=-1,gap;
        private int canceled;
        public readonly long Generation;
        public bool Failed,SignaledPlaying;
        public bool Cancelled=>Volatile.Read(ref canceled)!=0;
        public Session(AudioService owner,LibVLC engine,long generation,Uri? laboratoryOrigin)
        {
            this.owner=owner;Generation=generation;
            input=new ControlledInput(laboratoryOrigin);
            player=new MediaPlayer(engine);
            player.SetAudioFormat("S16N",48000,2);
            player.SetAudioCallbacks(Play,(_,_)=>{},(_,_)=>{},(_,_)=>{},_=>{});
            player.EncounteredError+=Terminal;
            player.EndReached+=Terminal;
        }
        private void Terminal(object? sender,EventArgs args)=>owner.Failure(Generation);
        public async Task StartAsync(AudioSource source)
        {
            string demux;
            if(source.Format==AudioFormat.Auto) {
                input.StartAuto(source.Address,source.VerifiedFormat);
                try {demux=await input.FormatReady;}
                catch {if(!Cancelled)owner.Failure(Generation,input.Failure is {} failure?failure with {Generation=Generation}:AudioFailure.Capture(Generation,"format-detection",code:"FORMAT_UNKNOWN"));return;}
            } else {demux=StreamFormatDetector.Demux(source.Format);input.Start(source.Address,demux);}
            transportMonitor=MonitorTransport();
            if(Cancelled)return;
            media=new Media(owner.engine,input,":demux="+demux);
            if(!player.Play(media))owner.Failure(Generation);
            watchdog=Watch();
        }
        private async Task MonitorTransport()
        {
            await input.Producer;
            // HTTP/policy failure is known before a decoder event. Never wait for native EOF
            // classification or the no-PCM watchdog to report an already failed transport.
            if(input.Error is not null)owner.Failure(Generation,input.Failure is {} failure?failure with {Generation=Generation}:AudioFailure.Capture(Generation,"transport"));
        }
        private async Task Watch()
        {
            try {
                while(!Cancelled) {
                    await Task.Delay(250,cancellation.Token);
                    double seen;lock(owner.gate)seen=last;
                    if(clock.Elapsed.TotalMilliseconds-(seen<0?0:seen)>15000) {owner.Failure(Generation,AudioFailure.Capture(Generation,"decoder",code:"PCM_TIMEOUT"));return;}
                }
            } catch(OperationCanceledException) { }
        }
        public void Cancel()
        {
            if(Interlocked.Exchange(ref canceled,1)==0) {cancellation.Cancel();input.Cancel();}
        }
        private void Play(IntPtr _,IntPtr buffer,uint count,long pts)
        {
            try {
                if(Cancelled)return;
                if(paceStart==0)paceStart=Stopwatch.GetTimestamp();
                var wait=pacedFrames*1000.0/48000-Stopwatch.GetElapsedTime(paceStart).TotalMilliseconds;
                if(wait>0&&cancellation.Token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(wait)))return;
                if(Cancelled)return;
                pacedFrames+=count;
                if(count>65536)throw new InvalidDataException("PCM block limit");
                int length=owner.pcmTap is null?(int)Math.Min(count*2L,2048):checked((int)count*2);
                var samples=System.Buffers.ArrayPool<short>.Shared.Rent(length);
                try { Marshal.Copy(buffer,samples,0,length);owner.Observe(this,samples,length,count); }
                finally {System.Buffers.ArrayPool<short>.Shared.Return(samples);}
            }
            catch(Exception error) {owner.Failure(Generation,AudioFailure.Capture(Generation,"pcm-callback",error));} // managed errors never cross the native ABI
        }
        public void Observe(short[] samples,int length,uint count)
        {
            frames+=count;callbacks++;
            for(int i=0;i<length;i++)if(samples[i]!=0)nonzero++;
            for(int i=2;i<length;i+=2)if((samples[i-2]<0&&samples[i]>=0)||(samples[i-2]>=0&&samples[i]<0))crossings++;
            sampleFrames+=Math.Max(0,length/2-1);
            var now=clock.Elapsed.TotalMilliseconds;
            if(first<0)first=now;
            if(last>=0)gap=Math.Max(gap,now-last);
            last=now;
        }
        public PcmSnapshot Snapshot()=>new(Generation,frames,nonzero,callbacks,first,last,gap,sampleFrames==0?0:crossings*48000.0/(2*sampleFrames));
        public async ValueTask DisposeAsync()
        {
            Cancel();
            // Serialized actor only: never called from native callbacks.
            player.Stop();
            // LibVLCSharp's event subscriptions own GCHandles; releasing MediaPlayer alone
            // does not detach them and would retain this session and its input buffers.
            player.EncounteredError-=Terminal;player.EndReached-=Terminal;
            player.Dispose();media?.Dispose();
            await input.Producer;
            if(transportMonitor is not null)await transportMonitor;
            if(watchdog is not null)await watchdog;
            input.Dispose();cancellation.Dispose();
        }
    }
}
