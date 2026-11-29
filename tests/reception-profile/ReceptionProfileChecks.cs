using TruckRadio.Audio;
using TruckRadio.Domain;

internal static class ReceptionProfileChecks
{
    public static void Run(Action<string,Action> check)
    {
        check("profile-clean-stereo-and-common-mono",()=>{
            var clean=Signal(0,8192,0);Near(clean.Left,.25,"clean left");Near(clean.Right,0,"clean right");
            var narrow=Signal(.125,8192,0);Near(narrow.Left,.1875,"half width left");Near(narrow.Right,.0625,"half width right");
            var mono=Signal(.20,8192,0);Near(mono.Left,.125,"mono averages channels");Near(mono.Right,.125,"mono in both channels");
            var common=Signal(.20,8192,8192);Near(common.Left,.25,"centered content retains gain");Near(common.Right,.25,"centered right");
            var opposite=Signal(.20,8192,-8192);Near(opposite.Left,0,"opposite phase cancels in mono");Near(opposite.Right,0,"no mono normalization");
        });
        check("profile-width-smooth-and-reversible-under-fast-telemetry",()=>{
            var m=Warm();var noise=Warm();
            Set(m,.20);Set(noise,.20);
            var start=Probe(m,noise);Near(start.Left,.25,"no width jump");Near(start.Right,0,"no crossfeed jump");
            AdvanceBoth(m,noise,250*48-1);Set(m,.20);Set(noise,.20);
            var halfway=Probe(m,noise);Near(halfway.Left,.1875,"half-second width fade halfway");
            AdvanceBoth(m,noise,250*48-1);var mono=Probe(m,noise);Near(mono.Left,mono.Right,"repeated telemetry cannot restart width fade");
            Set(m,0);Set(noise,0);var recovery=Probe(m,noise);Near(recovery.Left,recovery.Right,"recovery starts from mono");
            AdvanceBoth(m,noise,500*48-1);var restored=Probe(m,noise);Near(restored.Left,.25,"stereo restored");Near(restored.Right,0,"right restored");
        });
        check("profile-gain-bounds-strengthen-with-deterioration",()=>{
            double previousMean=1,previousDepth=0;
            foreach(double d in new[]{.20,.40,.60,.80}) {
                var gains=Enumerable.Range(0,1000).Select(i=>Levels(d,i/1000.0).PlayerGain!.Value).ToArray();
                double mean=gains.Average(),depth=(gains.Max()-gains.Min())/gains.Max();
                Assert(mean<=previousMean&&depth>=previousDepth,"lower mean and deeper fades through .80");
                previousMean=mean;previousDepth=depth;
            }
            Assert(Levels(.85,0).PlayerGain==0&&Levels(.85,.99).PlayerGain is >0 and <.15,"weak intermittent remnants near edge");
            Assert(Levels(.90,.99).PlayerGain==0&&Levels(1,.99).PlayerGain==0,"no random revival at or above .90");
            var durations=new HashSet<int>();
            for(int i=0;i<1000;i++)durations.Add(Levels(.6,i/1000.0).PlayerFadeMilliseconds);
            Assert(durations.Count>500&&durations.Min()>=700&&durations.Max()<1700,"no fixed fade period");
        });
        check("profile-independent-of-master-and-previous-gain",()=>{
            foreach(double d in new[]{0,.05,.125,.2,.4,.6,.8,.85,.9,1})foreach(double random in new[]{0,.5,.99}) {
                var expected=Levels(d,random);
                foreach(double master in new[]{0,.05,.3,1})foreach(double previous in new[]{0,.7,1}) {
                    var actual=ReceptionCalculator.Evaluate(Math.Sqrt(d+.15),master,previous,random);
                    Near(actual.PlayerGain!.Value,expected.PlayerGain!.Value,"normalized gain independent of volume/history");
                    Near(actual.StereoWidth,expected.StereoWidth,"width independent of volume/history");
                    Near(actual.Deterioration,d,"deterioration independent of volume/history");
                    Near(actual.NoiseVolume,d*master,"original noise curve preserved");
                }
            }
            var huge=ReceptionCalculator.Evaluate(double.MaxValue,0,0,.99);
            Assert(huge.NoiseVolume==0&&huge.PlayerGain==0&&huge.Deterioration==1,"finite huge q is silent at master zero");
        });
        check("profile-continuous-boundaries-and-bounded-controls",()=>{
            foreach(double edge in new[]{.05,.20,.40,.60,.80,.90})foreach(double random in new[]{0,.5,.99}) {
                var a=Levels(edge-1e-8,random);var b=Levels(edge+1e-8,random);
                Assert(Math.Abs(a.PlayerGain!.Value-b.PlayerGain!.Value)<1e-6&&Math.Abs(a.StereoWidth-b.StereoWidth)<1e-6,"no step at band boundary");
            }
            for(int i=0;i<=1000;i++) {
                var levels=Levels(i/1000.0,.73);
                Assert(levels.PlayerGain is >=0 and <=1&&levels.StereoWidth is >=0 and <=1,"bounded controls throughout reception range");
            }
        });
        check("profile-fast-telemetry-does-not-restart-gain-fade",()=>{
            var m=Warm();var target=Levels(.6,0);
            for(int i=0;i<4;i++){m.Reception(target,1);Advance(m,250*48);}
            Near(m.State.RadioGain,target.PlayerVolume,"entry fade completes despite four telemetry updates");
            target=Levels(.6,.9);m.Reception(target,1);double from=m.State.RadioGain;
            Advance(m,target.PlayerFadeMilliseconds*24);
            Near(m.State.RadioGain,(from+target.PlayerVolume)/2,"smooth halfway fade starts from actual PCM gain");
            m.Reception(Levels(.65,0),1);Advance(m,target.PlayerFadeMilliseconds*24);
            Near(m.State.RadioGain,target.PlayerVolume,"mid-fade geographic update does not restart gain envelope");
            Near(m.State.GeographicNoiseGain,.65,"geographic noise still follows movement");
        });
        check("profile-cutoff-and-clear-recovery-bypass-random-fade",()=>{
            foreach(double master in new[]{1,.3}) {
                var m=Warm();m.SetVolume(master);Set(m,.6,0,master);Advance(m,250*48);
                double before=m.State.RadioGain;Set(m,.90,.99,master);
                Near(m.State.RadioGain,before,"cutoff begins without jump");
                for(int i=0;i<4;i++){Set(m,.90,.99,master);Advance(m,250*48);if(i==1)Near(m.State.RadioGain,before/2,"cutoff halfway");}
                Near(m.State.RadioGain,0,"cutoff completes after one second");
                Set(m,1,.99,master);Advance(m,2000*48);Near(m.State.RadioGain,0,"no revival while lost");
                Set(m,0,0,master);Near(m.State.RadioGain,0,"clear recovery starts at silence");
                for(int i=0;i<4;i++){Set(m,0,0,master);Advance(m,250*48);if(i==1)Near(m.State.RadioGain,master/2,"clear recovery halfway");}
                Near(m.State.RadioGain,master,"clear recovery completes");
            }
        });
        check("profile-recovery-to-weak-signal-respects-weak-ceiling",()=>{
            var m=Warm();Set(m,1);Advance(m,1000*48);Set(m,.85,.9);
            double target=Levels(.85,.9).PlayerVolume;
            Advance(m,500*48);Near(m.State.RadioGain,target/2,"weak recovery never jumps to full gain");
            Set(m,.85,.9);Advance(m,500*48);Near(m.State.RadioGain,target,"weak recovery completes at weak target");
            Assert(target>0&&target<.15,"weak recovery remains weak");
        });
        check("profile-new-station-starts-with-weak-reception",()=>{
            foreach(double deterioration in new[]{.85,.98})foreach(bool receivesUpdate in new[]{false,true}) {
                var m=new ReceptionMixer(17);var noise=new ReceptionMixer(17);
                var weak=Levels(deterioration,.9);
                foreach(var mixer in new[]{m,noise}) {
                    mixer.BeginSwitch(1,1,levels:receivesUpdate?Levels(0):weak);
                    Advance(mixer,4100*48);
                    if(receivesUpdate)Set(mixer,deterioration,.9);
                    Advance(mixer,4225*48-4100*48);
                    Assert(mixer.State.RadioGain<=weak.PlayerVolume,"fade-in stays within the weak reception target");
                }
                var halfway=Probe(m,noise);
                Near(halfway.Left,halfway.Right,"incoming station is mono from its first audible samples");
                AdvanceBoth(m,noise,4500*48-4225*48-1);
                double target=weak.PlayerVolume;
                Near(m.State.RadioGain,target,"new station starts at the latest reception gain");
                Near(m.State.GeographicNoiseGain,deterioration,"geographic noise is present at the reveal");
                var sample=Probe(m,noise);
                Near(sample.Left,.125*target,"incoming PCM follows weak mono reception");
                Near(sample.Right,.125*target,"incoming PCM follows weak mono reception in both channels");
            }
        });
        check("profile-muted-reception-and-master-volume-do-not-reconnect",()=>{
            var m=Warm();m.SetVolume(0);Set(m,1,.99,0);Advance(m,1000*48);
            m.SetVolume(.3);Near(m.State.RadioGain,0,"unmuting lost reception cannot revive station");
            Set(m,.6,.9,.3);Advance(m,1000*48);double before=m.State.RadioGain;
            m.SetVolume(.6);Near(m.State.RadioGain,before*2,"master scales current gain immediately");
            m.Reception(Levels(.6,.9,.6),.6);Near(m.State.RadioGain,before*2,"next telemetry does not undo volume scaling");
            m.SetVolume(0);var samples=new float[960];m.Render(samples);Assert(samples.All(v=>v==0),"master mute includes static");
            Assert(m.State.SourceGeneration==1&&m.State.Generation==1,"volume changes preserve source generation");
        });
        check("profile-switch-and-stop-clear-reception-state",()=>{
            var m=Warm();Set(m,1);Advance(m,1000*48);m.BeginSwitch(2,1);Advance(m,4500*48);
            Near(m.State.RadioGain,1,"new station not stuck at cutoff");
            var output=new float[2];m.Feed(2,new short[]{8192,0});m.Render(output);
            Near(output[0],.25,"new station starts with original stereo");Near(output[1],0,"new station has no stale crossfeed");
            Set(m,.85);m.Stop(3);Advance(m,2000*48);m.Render(output);
            Assert(output.All(v=>v==0)&&!m.Feed(2,new short[]{8192,0}),"Stop cancels effects and rejects stale PCM");
        });
    }

    private static ReceptionLevels Levels(double deterioration,double random=.5,double master=1)
        => ReceptionCalculator.Evaluate(Math.Sqrt(deterioration+.15),master,master,random);
    private static void Set(ReceptionMixer m,double d,double random=.5,double master=1)=>m.Reception(Levels(d,random,master),master);
    private static ReceptionMixer Warm(){var m=new ReceptionMixer(17);m.BeginSwitch(1,1);Advance(m,4500*48);_ =m.TakeReplacement();return m;}
    private static void Advance(ReceptionMixer m,int frames){var scratch=new float[960];while(frames>0){int n=Math.Min(frames,480);m.Render(scratch.AsSpan(0,n*2));frames-=n;}}
    private static void AdvanceBoth(ReceptionMixer m,ReceptionMixer noise,int frames){Advance(m,frames);Advance(noise,frames);}
    // Identical seeded noise cancels, exposing only the station's real PCM.
    private static (double Left,double Right) Probe(ReceptionMixer m,ReceptionMixer noise,short left=8192,short right=0)
    {
        m.Feed(m.State.SourceGeneration,new short[]{left,right});var a=new float[2];var b=new float[2];m.Render(a);noise.Render(b);
        return (a[0]-b[0],a[1]-b[1]);
    }
    private static (double Left,double Right) Signal(double d,short left,short right)
    {
        var m=Warm();var noise=Warm();Set(m,d);Set(noise,d);AdvanceBoth(m,noise,2000*48);return Probe(m,noise,left,right);
    }
    private static void Near(double actual,double expected,string reason)=>Assert(Math.Abs(actual-expected)<1e-6,reason+$": {actual} vs {expected}");
    private static void Assert(bool value,string reason){if(!value)throw new Exception(reason);}
}
