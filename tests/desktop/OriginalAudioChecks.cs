using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using TruckRadio.Audio;
using TruckRadio.Domain;

internal static partial class Program
{
    private static void OriginalAudioChecks()
    {
        Directory.CreateDirectory(lab);
        var directory=Path.Combine(root,"data/audio/local-radio");
        static void Advance(ReceptionMixer mixer,int frames) {var data=new float[960];while(frames>0){int n=Math.Min(480,frames);mixer.Render(data.AsSpan(0,n*2));frames-=n;}}
        using(var original=OriginalRadioNoise.Load(directory)) {
            var mixer=new ReceptionMixer(originalNoise:original);mixer.BeginSwitch(1,1);Advance(mixer,4500*48);
            using var reference=File.OpenRead(Path.Combine(directory,"whitestatic.pcm"));
            foreach(var signal in new[]{100d,85d,60d,0d}) {
                double amount=1-signal/100,q=Math.Sqrt(amount+.15);
                mixer.Reception(ReceptionCalculator.Evaluate(q,1,mixer.State.RadioGain,.5),1);
                reference.Position=mixer.State.Frame*4;var bytes=new byte[19200];reference.ReadExactly(bytes);
                var output=new float[9600];mixer.Render(output);
                Assert(output.Select((sample,i)=>Math.Abs(sample-BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i*2,2))/32768.0*amount)).Max()<1e-6,
                    "original whitestatic PCM matches source waveform and original gain at signal "+signal);
            }
            mixer.SetVolume(0);var silent=new float[960];mixer.Render(silent);Assert(silent.All(x=>x==0),"master mute silences original recordings");
            mixer.SetVolume(.2);mixer.Stop(2);mixer.Render(silent);Assert(silent.All(x=>x==0),"Stop silences original recordings and envelopes");
        }
        using(var original=OriginalRadioNoise.Load(directory)) {
            var mixer=new ReceptionMixer(originalNoise:original);mixer.BeginSwitch(1,1);
            var output=new float[9600];mixer.Render(output);
            using var reference=File.OpenRead(Path.Combine(directory,"radio_switch.pcm"));var bytes=new byte[output.Length*2];reference.ReadExactly(bytes);
            Assert(output.Select((sample,i)=>Math.Abs(sample-BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i*2,2))/32768.0*((i/2)/120000.0))).Max()<1e-6,
                "original radio_switch PCM follows the 2500 ms linear ramp without normalization");
            mixer.Stop(2);Advance(mixer,1000*48);mixer.BeginSwitch(3,1);mixer.Render(output);
            reference.Position=4800*4;reference.ReadExactly(bytes);
            Assert(output.Select((sample,i)=>Math.Abs(sample-BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i*2,2))/32768.0*((i/2)/120000.0))).Max()<1e-6,
                "transition recording resumes its position after Stop instead of restarting every switch");
        }
        var pure=new ReceptionMixer();pure.BeginSwitch(1,1);Advance(pure,4500*48);pure.Reception(new(0,.4,0),1);
        var clear=ReceptionCalculator.Evaluate(0,1,.4,0);var weak=ReceptionCalculator.Evaluate(Math.Sqrt(.6+.15),1,.4,0);
        Assert(clear.PlayerVolume==1&&weak.PlayerVolume<.4&&weak.StereoWidth==0,
            "new reception profile restores clear gain and attenuates weak mono reception");
        pure.Reception(weak,1);Advance(pure,500*48);
        Assert(Math.Abs(pure.State.RadioGain-(.4+weak.PlayerVolume)/2)<1e-12,"profile entry fades from actual gain over one second");
        Advance(pure,500*48);
        var next=ReceptionCalculator.Evaluate(Math.Sqrt(.6+.15),1,pure.State.RadioGain,.9);pure.Reception(next,1);Advance(pure,next.PlayerFadeMilliseconds*48);
        Assert(Math.Abs(pure.State.RadioGain-next.PlayerVolume)<1e-12&&next.PlayerVolume>weak.PlayerVolume,"weak recovery remains within profile bounds");

        string tiny=Path.Combine(lab,"noise-fixture");Directory.CreateDirectory(tiny);
        var frames=new short[]{3276,-3276,8192,-8192};var data=new byte[8];for(int i=0;i<frames.Length;i++)BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i*2,2),frames[i]);
        foreach(string name in new[]{"whitestatic","radio_switch"})File.WriteAllBytes(Path.Combine(tiny,name+".pcm"),data);
        var files=new[]{"whitestatic","radio_switch"}.ToDictionary(name=>name,name=>new{file=name+".pcm",bytes=8,sha256=Convert.ToHexString(SHA256.HashData(data))});
        File.WriteAllText(Path.Combine(tiny,"prepared.json"),JsonSerializer.Serialize(new{schemaVersion=1,sampleRate=48000,channels=2,format="s16le",files}));
        using(var clip=OriginalRadioNoise.Load(tiny)) {
            bool loops=true;for(int i=0;i<9;i++){clip.Geographic(out double left,out double right);loops&=left==frames[(i%2)*2]/32768.0&&right==frames[(i%2)*2+1]/32768.0;}
            Assert(loops,"looped original PCM preserves stereo and wraps exactly at clip end");
        }
        data[0]^=1;File.WriteAllBytes(Path.Combine(tiny,"radio_switch.pcm"),data);bool rejected=false;
        try {using var _=OriginalRadioNoise.Load(tiny);}catch(InvalidDataException){rejected=true;}
        Assert(rejected,"corrupt original asset fails loudly instead of substituting generated noise");
        using(var exclusive=new FileStream(Path.Combine(tiny,"whitestatic.pcm"),FileMode.Open,FileAccess.Write,FileShare.None))
            Assert(exclusive.CanWrite,"partial original-asset initialization releases already-opened handles");
        SaveNew("original-noise-pcm.json",new{passed=true,checks,physicalAudio=false,recordings=true,generatedNoiseOnlyInSyntheticFixtures=true});
    }
}
