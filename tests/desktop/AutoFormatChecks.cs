using System.Diagnostics;
using System.IO;
using TruckRadio.Audio;
using TruckRadio.Application;
using TruckRadio.Data;
using TruckRadio.Desktop;

internal static partial class Program
{
    private static async Task AutoFormatChecks(Uri origin)
    {
        var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
        var formats=new List<object>();
        await using(var counterService=new AudioService(native,manifest,_=>new(new Uri(origin,"/auto/hls-counter"),AudioFormat.Auto),origin)) {
            await counterService.ApplyAsync(new(1,0,1,AudioActionKind.Play,"hls-counter",null,null,null));
            await Until(()=>counterService.Capture is {Frames:>48000}||counterService.LastFailure is not null,5000);
            Assert(counterService.LastFailure is null&&counterService.Capture is {Frames:>48000,NonzeroSamples:>0},"HLS discontinuity sequence metadata does not mean a discontinuity tag and decodes real PCM");
        }
        foreach(var path in new[]{"/auto/hls-discontinuity","/auto/hls-counter-invalid","/auto/hls-counter-change"}) {
            await using var invalidService=new AudioService(native,manifest,_=>new(new Uri(origin,path),AudioFormat.Auto),origin);
            await invalidService.ApplyAsync(new(1,0,1,AudioActionKind.Play,"hls-policy",null,null,null));
            await Until(()=>invalidService.LastFailure is not null,6000);
            Assert(invalidService.LastFailure is {Code:"InvalidDataException"},"HLS rejects actual discontinuity, invalid counter or changing timeline: "+path);
        }
        foreach(var (path,frequency) in new[]{("/stream/mp3",440),("/stream/aac-lc",660),("/stream/he-aac",0),("/stream/hls-ts",660),("/stream/hls-fmp4",660),("/stream/icy",440),("/auto/pls",660),("/auto/m3u",440),("/auto/unlabelled-hls",660),("/auto/mislabelled-aac",660)}) {
            await using var service=new AudioService(native,manifest,_=>new(new Uri(origin,path),AudioFormat.Auto,AudioFormat.Mp3),origin);
            await service.ApplyAsync(new(1,0,1,AudioActionKind.Play,"auto",null,null,null));
            await Until(()=>service.Capture is {Frames:>48000}||service.LastFailure is not null,4000);
            SaveNew("auto-"+path.Replace('/','_')+".json",new {path,pcm=service.Capture,failure=service.LastFailure});
            Assert(service.LastFailure is null&&service.Capture is {Frames:>48000,NonzeroSamples:>0} pcm&&(frequency==0||Math.Abs(pcm.FrequencyHz-frequency)<50),"Auto decodes supported bytes regardless of stale MP3 hint: "+path);
            formats.Add(new {path,pcm=service.Capture});
        }
        foreach(var (path,code) in new[]{("/auto/ogg","UNSUPPORTED_OGG"),("/auto/html","NOT_AUDIO_HTML"),("/auto/unknown","FORMAT_UNKNOWN")}) {
            await using var service=new AudioService(native,manifest,_=>new(new Uri(origin,path),AudioFormat.Auto,path=="/auto/ogg"?AudioFormat.Mp3:null),origin);
            await service.ApplyAsync(new(1,0,1,AudioActionKind.Play,"unsupported",null,null,null));
            Assert(service.LastFailure is {Stage:"format-detection"}&&service.LastFailure.Code==code&&service.Capture is not {Frames:>0},"Auto reports a bounded specific format failure: "+code);
        }
        await using(var service=new AudioService(native,manifest,_=>new(new Uri(origin,"/auto/body-stall"),AudioFormat.Auto),origin)) {
            var play=service.ApplyAsync(new(1,0,1,AudioActionKind.Play,"stall",null,null,null));
            await Task.Delay(150);var watch=Stopwatch.StartNew();
            await service.ApplyAsync(new(2,0,1,AudioActionKind.Stop,null,null,null,null));await play;
            Assert(watch.ElapsedMilliseconds<500&&service.Status.ActiveGeneration is null&&service.Capture is not {Frames:>0},"Stop cancels format detection without waiting for network deadline");
        }
        await using(var service=new AudioService(native,manifest,id=>new(new Uri(origin,id=="stall"?"/auto/body-stall":"/tone/high"),AudioFormat.Auto),origin)) {
            var old=service.ApplyAsync(new(1,0,1,AudioActionKind.Play,"stall",null,null,null));await Task.Delay(100);
            await service.ApplyAsync(new(2,0,2,AudioActionKind.Play,"latest",null,null,null));await old;
            await Until(()=>service.Capture is {Generation:2,Frames:>2000},4000);
            Assert(service.Capture is {} pcm&&Math.Abs(pcm.FrequencyHz-880)<40&&service.LastFailure is null,"new station cancels old detection and only latest generation decodes");
        }
        await using(var service=new AudioService(native,manifest,_=>new(new Uri(origin,"/auto/body-stall"),AudioFormat.Auto),origin)) {
            var watch=Stopwatch.StartNew();await service.ApplyAsync(new(1,0,1,AudioActionKind.Play,"timeout",null,null,null));
            Assert(watch.ElapsedMilliseconds<9500&&service.LastFailure is {Stage:"transport",Code:"STREAM_DATA_TIMEOUT",TransportPhase:"response-body",ReceivedBytes:0},"Auto distinguishes an eight-second wait for missing audio bytes from a format error");
            Assert(service.LastFailure!.Causes.Any(c=>c.Type.Contains("CanceledException")),"timeout diagnostics retain the original cancellation cause without URL messages");
        }
        foreach(var (path,code,stage,bytes) in new[]{("/auto/header-stall","STREAM_RESPONSE_TIMEOUT","transport",0L),("/auto/prefix-stall","FORMAT_TIMEOUT","format-detection",512L)}) {
            await using var service=new AudioService(native,manifest,_=>new(new Uri(origin,path),AudioFormat.Auto),origin);
            await service.ApplyAsync(new(1,0,1,AudioActionKind.Play,"timeout",null,null,null));
            Assert(service.LastFailure is {} f&&f.Code==code&&f.Stage==stage&&f.ReceivedBytes==bytes,"timeout identifies whether response headers or a usable prefix were missing: "+code);
        }
        var closingService=new AudioService(native,manifest,_=>new(new Uri(origin,"/auto/body-stall"),AudioFormat.Auto),origin);
        var closingPlay=closingService.ApplyAsync(new(1,0,1,AudioActionKind.Play,"closing",null,null,null));await Task.Delay(100);
        var closeWatch=Stopwatch.StartNew();await closingService.DisposeAsync();await closingPlay;
        Assert(closeWatch.ElapsedMilliseconds<500&&closingService.Status.ActiveGeneration is null,"close cancels pending Auto detection without a late decoder start");
        var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));var hints=VerifiedStreamFormats.Load(root,package);
        var halloween=package.Stations.Where(s=>s.Name is "Halloween Radio" or "Halloween Radio Oldies").ToArray();
        Assert(halloween.Length==2&&halloween.All(s=>s.StreamId is not null&&hints[s.Id]==AudioFormat.Aac),"verified StreamId evidence maps both Halloween stations to AAC");
        AudioSource? resolved=null;
        await using(var session=LabSession(package,resolve=> {resolved=resolve(halloween[0].Id);return new FakePlayer();},hints)) {
            Assert(session.Format==AudioFormat.Auto,"session starts in Auto format with no playback");
            await session.DispatchAsync(new SelectManual(halloween[0].Id));
            Assert(resolved is {Format:AudioFormat.Auto,VerifiedFormat:AudioFormat.Aac},"production station resolution carries Auto mode and verified format evidence");
        }
        var cacheRoot=Path.Combine(lab,"invalid-format-evidence");Directory.CreateDirectory(Path.Combine(cacheRoot,"data/playback"));
        var cachePath=Path.Combine(cacheRoot,"data/playback/verified-formats.json");
        File.WriteAllText(cachePath,"{broken");Assert(VerifiedStreamFormats.Load(cacheRoot,package).Count==0,"corrupt evidence falls back to detection without blocking startup");
        File.WriteAllText(cachePath,"{\"schemaVersion\":1,\"catalogSnapshot\":\"other-snapshot\",\"streams\":[]}");
        Assert(VerifiedStreamFormats.Load(cacheRoot,package).Count==0,"format evidence from another catalog snapshot is ignored");
        var rows=package.Stations.Where(s=>s.Playable).Take(2).ToArray();MixedAudioPlayer? mixed=null;var sink=new SilentSink();
        var vm=LabModel(root,p=>LabSession(p,_=>mixed=new MixedAudioPlayer(native,manifest,
            id=>new(new Uri(origin,id==rows[0].Id?"/auto/body-stall":"/stream/aac-lc"),AudioFormat.Auto,AudioFormat.Mp3),origin,sink)));
        try {
            await vm.InitializeAsync();Assert(vm.Format==AudioFormat.Auto,"WPF defaults to automatic stream format detection");
            vm.Selected=vm.Visible.First(s=>s.Entry.Id==rows[0].Id);vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);
            await Until(()=>mixed?.Status.StartedSessions==1,4000);
            long oldGeneration=mixed!.Status.ActiveGeneration!.Value;
            vm.Selected=vm.Visible.First(s=>s.Entry.Id==rows[1].Id);vm.TuneCommand.Execute(null);await Until(()=>!vm.Busy);
            await Until(()=>mixed.Status.ActiveGeneration!=oldGeneration,500);
            Assert(mixed.Status.ActiveGeneration!=oldGeneration,"WPF station switch cancels old Auto detection before the replacement fade deadline");
            await Until(()=>mixed.Capture is {Frames:>48000}||mixed.LastFailure is not null,8000);await vm.TickAsync();
            Assert(mixed.LastFailure is null&&mixed.Capture is {} pcm&&Math.Abs(pcm.FrequencyHz-660)<50&&vm.Current?.StationId==rows[1].Id,"WPF switches from pending detection to latest AAC without changing the Auto selector");
            await Until(()=>!mixed.MixedCapture.Mixer.Transitioning,6000);
            var generation=vm.Current!.Generation;long sessions=mixed.Status.StartedSessions;
            vm.Volume=0;await Until(()=>!vm.Busy);
            Assert(mixed.MixedCapture.Mixer.RadioGain==0&&mixed.MixedCapture.Mixer.TransitionNoiseGain==0,"WPF volume zero reaches mixer without telemetry and mutes its radio/noise gains");
            vm.Volume=25;await Until(()=>!vm.Busy);
            Assert(Math.Abs(mixed.MixedCapture.Mixer.RadioGain-.25)<1e-9&&vm.Current.Generation==generation&&mixed.Status.StartedSessions==sessions,"WPF restores volume during live manual playback without reconnecting the stream");
            vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);long written=sink.Frames;await Task.Delay(100);
            Assert(vm.Current is {Playback:PlaybackState.Stopped,PlayRequested:false}&&sink.Frames==written,"WPF Stop cancels Auto playback and prevents subsequent PCM output");
        } finally {await vm.CloseAsync();}
        Assert(sink.Disposals==1,"WPF Auto playback closes its owned output once");
        SaveNew("auto-format-results.json",new {passed=true,physicalAudio=false,publicStreams=false,hintCount=hints.Count,formats});
    }
}
