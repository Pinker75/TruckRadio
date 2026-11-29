// Transition schedule adapted from ETS2 Local Radio main.js setRadioStation,
// commit 58596d4dcc2eca65694ece5cd22300f18f3d8cda, Koenvh1 and contributors.
// Derivative file under MPL-2.0; see LICENSE.MPL-2.0.md.
using TruckRadio.Domain;

namespace TruckRadio.Audio;

public sealed record MixerState(long Frame,long Generation,long SourceGeneration,double RadioGain,
    double GeographicNoiseGain,double TransitionNoiseGain,bool Transitioning,bool Running,bool SourceReady,
    long RejectedSourceBlocks,long DroppedFrames);

/// <summary>Sample-clock mixer. Single-owner control/render; the live host serializes access.</summary>
public sealed class ReceptionMixer
{
    public const int SampleRate=48000;
    private sealed class Ramp
    {
        private long start,end;private double from,to;private bool linear;
        public double At(long frame) {
            if(frame>=end)return to;
            if(frame<=start)return from;
            var t=(double)(frame-start)/(end-start);var ease=linear?t:(1-Math.Cos(Math.PI*t))/2;
            return from+(to-from)*ease;
        }
        public void Set(long frame,double target,int milliseconds=0,bool linear=false) {
            from=At(frame);to=target;start=frame;end=frame+milliseconds*48L;this.linear=linear;
        }
        public void Scale(double factor) {from*=factor;to*=factor;}
    }
    private readonly Ramp radio=new(),transitionNoise=new(),stereoWidth=new();
    private readonly short[] buffer=new short[SampleRate*2*2]; // two seconds stereo
    private int read,count;private long frame,generation=-1,sourceGeneration=-1,begin;
    private long rejected,dropped,nextReceptionFade;private bool running,transitioning,replaced,delivered,rising,returned,ready;
    private double volume=1,geoNoise;private uint noiseState;
    private int receptionBand=-1;
    private double targetStereoWidth=1;
    private ReceptionLevels? pendingReception;
    private readonly OriginalRadioNoise? originalNoise;
    public bool NoiseEnabled {get;private set;}=true;
    public ReceptionMixer(uint seed=0x6d2b79f5,OriginalRadioNoise? originalNoise=null) {noiseState=seed==0?1:seed;this.originalNoise=originalNoise;stereoWidth.Set(0,1);}
    public MixerState State=>new(frame,generation,sourceGeneration,radio.At(frame)*volume,geoNoise*(1-transitionNoise.At(frame))*volume,
        transitionNoise.At(frame)*volume,transitioning,running,ready,rejected,dropped);
    public void BeginSwitch(long nextGeneration,double masterVolume,bool hasSource=true,ReceptionLevels? levels=null)
    {
        Unit(masterVolume);
        if(nextGeneration<=generation)throw new ArgumentException("New generation required");
        // Keep the old source's absolute fade at the switch boundary. Envelopes
        // thereafter use unit gain; live master changes multiply radio and noise.
        double basis=masterVolume>0?masterVolume:1;
        radio.Scale(volume/basis);
        generation=nextGeneration;volume=masterVolume;begin=frame;running=true;
        transitioning=true;replaced=delivered=rising=returned=false;geoNoise=0;nextReceptionFade=0;
        receptionBand=-1;pendingReception=null;
        radio.Set(frame,0,2000);transitionNoise.Set(frame,hasSource?1:0,2500,true);
        Reception(levels,masterVolume);
    }
    public void Stop(long nextGeneration)
    {
        generation=Math.Max(generation,nextGeneration);running=transitioning=false;
        sourceGeneration=-1;ready=false;read=count=0;geoNoise=0;nextReceptionFade=0;radio.Set(frame,0);transitionNoise.Set(frame,0);
        receptionBand=-1;pendingReception=null;targetStereoWidth=1;stereoWidth.Set(frame,1);
    }
    public void SetNoiseEnabled(bool enabled) {NoiseEnabled=enabled;if(!enabled){geoNoise=0;targetStereoWidth=1;stereoWidth.Set(frame,1,500);}}
    public void SetVolume(double masterVolume) {Unit(masterVolume);volume=masterVolume;}
    public void Reception(ReceptionLevels? levels,double masterVolume)
    {
        Unit(masterVolume);
        volume=masterVolume;
        if(!running||levels is null)return;
        Unit(levels.NoiseVolume);Unit(levels.PlayerVolume);Unit(levels.StereoWidth);Unit(levels.Deterioration);
        if(levels.PlayerGain is double normalizedGain)Unit(normalizedGain);
        if(levels.PlayerFadeMilliseconds!=0&&(levels.PlayerFadeMilliseconds<700||levels.PlayerFadeMilliseconds>1700))throw new ArgumentException("Unknown reception envelope");
        if(transitioning&&!rising) {pendingReception=levels;return;}
        ApplyReception(levels,transitioning?(int)((begin+204000-frame)/48):null);
    }
    private void ApplyReception(ReceptionLevels levels,int? startupFade=null)
    {
        if(!NoiseEnabled) {geoNoise=0;return;}
        geoNoise=levels.PlayerGain.HasValue||volume==0?levels.Deterioration:Math.Clamp(levels.NoiseVolume/volume,0,1);
        if(targetStereoWidth!=levels.StereoWidth) {
            targetStereoWidth=levels.StereoWidth;stereoWidth.Set(frame,targetStereoWidth,startupFade.HasValue?0:500);
        }
        double target=levels.PlayerGain??(volume>0?Math.Clamp(levels.PlayerVolume/volume,0,1):radio.At(frame));
        int band=levels.Deterioration>=0.90?2:levels.Deterioration>0.20?1:0;
        if(startupFade is int durationAtStart) {
            receptionBand=band;
            radio.Set(frame,target,durationAtStart);nextReceptionFade=frame+durationAtStart*48L;
            return;
        }
        // Explicit zero-duration controls are also used by synthetic PCM checks.
        if(levels.PlayerFadeMilliseconds==0) {radio.Set(frame,target);nextReceptionFade=0;receptionBand=-1;return;}
        // Loss, clear reception and recovery bypass an unfinished random fade.
        // Repeated telemetry in the same band must never restart that fade.
        if(band==receptionBand&&(band!=1||frame<nextReceptionFade))return;
        int duration=band!=receptionBand?1000:levels.PlayerFadeMilliseconds;
        receptionBand=band;
        radio.Set(frame,target,duration);nextReceptionFade=frame+duration*48L;
    }
    public bool Feed(long source,ReadOnlySpan<short> samples)
    {
        if(!running||source!=sourceGeneration) {rejected++;return false;}
        if((samples.Length&1)!=0)throw new ArgumentException("Stereo samples required");
        if(samples.Length>=buffer.Length) {dropped+=(count+samples.Length-buffer.Length)/2;read=count=0;samples=samples[^buffer.Length..];}
        if(count+samples.Length>buffer.Length) {var skip=count+samples.Length-buffer.Length;read=(read+skip)%buffer.Length;count-=skip;dropped+=skip/2;}
        for(int i=0;i<samples.Length;i++)buffer[(read+count+i)%buffer.Length]=samples[i];
        count+=samples.Length;if(samples.Length>0)ready=true;return true;
    }
    // Called at the render boundary, never from a decoder callback. No obsolete timer is retained.
    public long? TakeReplacement()
    {
        ReplaceIfDue();
        if(!running||!replaced||delivered)return null;
        delivered=true;return generation;
    }
    private void ReplaceIfDue() {if(running&&transitioning&&!replaced&&frame>=begin+96000){replaced=true;sourceGeneration=generation;ready=false;read=count=0;}}
    private void AdvanceEnvelopes()
    {
        if(!transitioning)return;
        ReplaceIfDue();
        if(replaced&&!rising&&targetStereoWidth!=1) {targetStereoWidth=1;stereoWidth.Set(frame,1);}
        if(!rising&&frame>=begin+201600) {
            if(NoiseEnabled&&pendingReception is {} levels)ApplyReception(levels,50);
            else radio.Set(frame,1,50);
            pendingReception=null;
            transitionNoise.Set(frame,0,200);rising=true;
        }
        if(!returned&&frame>=begin+204000) {returned=true;transitioning=false;}
    }
    public void Render(Span<float> output)
    {
        if((output.Length&1)!=0)throw new ArgumentException("Stereo output required");
        for(int i=0;i<output.Length;i+=2,frame++) {
            AdvanceEnvelopes();
            double gain=running?radio.At(frame):0,noise=running?transitionNoise.At(frame):0;
            double geographicGain=geoNoise*(1-noise);
            double geoLeft=0,geoRight=0,switchLeft=0,switchRight=0;
            if(originalNoise is not null&&running) {
                originalNoise.Geographic(out geoLeft,out geoRight);
                if(transitioning||noise>0)originalNoise.Transition(out switchLeft,out switchRight);
            }
            double left=0,right=0;
            if(count>=2) {
                left=buffer[read]/32768.0;read=(read+1)%buffer.Length;
                right=buffer[read]/32768.0;read=(read+1)%buffer.Length;count-=2;
            }
            double mid=(left+right)/2,side=(left-right)/2*stereoWidth.At(frame);
            for(int channel=0;channel<2;channel++) {
                double sample=channel==0?mid+side:mid-side;
                double geographic=originalNoise is null?NextNoise():(channel==0?geoLeft:geoRight);
                double switching=originalNoise is null?NextNoise():(channel==0?switchLeft:switchRight);
                output[i+channel]=(float)Math.Clamp((sample*gain+geographic*geographicGain+switching*noise)*volume,-1,1);
            }
        }
        AdvanceEnvelopes();
    }
    private double NextNoise() {noiseState^=noiseState<<13;noiseState^=noiseState>>17;noiseState^=noiseState<<5;return noiseState/2147483648.0-1;}
    private static void Unit(double value) {if(!double.IsFinite(value)||value<0||value>1)throw new ArgumentOutOfRangeException(nameof(value));}
}
