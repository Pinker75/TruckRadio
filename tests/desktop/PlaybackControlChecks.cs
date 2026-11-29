using System.Diagnostics;
using System.IO;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Data;
using TruckRadio.Desktop;

internal static partial class Program
{
    private static async Task PlaybackControlChecks(Uri origin)
    {
        var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
        var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));var rows=package.Stations.Where(s=>s.Playable).Take(2).ToArray();
        var sink=new SilentSink();MixedAudioPlayer? player=null;
        var vm=LabModel(root,p=>LabSession(p,_=>player=new MixedAudioPlayer(native,manifest,
            id=>new(new Uri(origin,id==rows[0].Id?"/tone/low":"/tone/high"),AudioFormat.Mp3),origin,sink)));
        await vm.InitializeAsync();vm.Selected=vm.Visible.First(s=>s.Entry.Id==rows[0].Id);
        vm.TuneCommand.Execute(null);await Until(()=>!vm.Busy);
        Assert(vm.Current?.Playback==PlaybackState.Buffering,"WPF loading state is visible during transition");
        vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);await Task.Delay(2300);
        await vm.TickAsync();
        Assert(player!.Status.StartedSessions==0&&player.Status.ActiveGeneration is null&&vm.Current is {Playback:PlaybackState.Stopped,PlayRequested:false},"Stop during loading cancels deferred decoder and prevents late playback");
        var afterStop=sink.Frames;await Task.Delay(50);Assert(sink.Frames==afterStop,"Stop during loading prevents further PCM output");
        async Task WaitForTone(double frequency) {
            var watch=Stopwatch.StartNew();
            while(watch.Elapsed.TotalSeconds<8) {
                await vm.TickAsync();
                if(player.LastFailure is not null||vm.Error.Length>0)throw new InvalidOperationException("Controlled switching failed");
                if(player.Capture is {Frames:>5000} pcm&&Math.Abs(pcm.FrequencyHz-frequency)<35&&!player.MixedCapture.Mixer.Transitioning)return;
                await Task.Delay(20);
            }
            throw new TimeoutException("Controlled tone was not ready");
        }
        vm.TuneCommand.Execute(null);await Until(()=>!vm.Busy);await WaitForTone(440);
        long firstGeneration=player.Status.LatestGeneration;
        vm.Selected=vm.Visible.First(s=>s.Entry.Id==rows[1].Id);vm.TuneCommand.Execute(null);await Until(()=>!vm.Busy);await WaitForTone(880);
        Assert(player.Status.LatestGeneration>firstGeneration&&vm.Current?.StationId==rows[1].Id,"WPF switching reaches the latest real decoded station");
        var playing=player.MixedCapture;
        Assert(playing.Mixer.SourceReady&&playing.Mixer.RadioGain>0&&playing.Peak<=.100001,"steady radio and original transition-noise sum stay within their gain bounds");
        vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);await Task.Delay(100);
        Assert(player.Status.ActiveGeneration is null&&!player.MixedCapture.Mixer.Running&&vm.Current?.Playback==PlaybackState.Stopped,"WPF Stop terminates decoder after ordinary switching");
        await vm.CloseAsync();Assert(sink.Disposals==1,"WPF close disposes silent owned output once");
        SaveNew("playback-control-results.json",new {passed=true,audioDeviceUsed=false,publicStreams=false,source=player.Capture,peak=playing.Peak});
    }
}
