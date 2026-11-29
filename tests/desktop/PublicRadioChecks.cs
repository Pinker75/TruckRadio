using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Data;
using TruckRadio.Desktop;

internal static partial class Program
{
    private static string PublicStationName=>Environment.GetEnvironmentVariable("TRUCKRADIO_TEST_STATION")??"Mon petit France Inter";
    private static async Task<(byte[] Bytes,Uri Basis)> PublicResource(ControlledHttp http,Uri uri,int limit,CancellationToken token)
    {
        var opened=await http.Open(uri,token);
        using var response=opened.Response;
        using var stream=await response.Content.ReadAsStreamAsync(token);
        using var bytes=new MemoryStream();var buffer=new byte[32768];
        while(true) {
            int count=await ControlledHttp.Read(stream,buffer,token);if(count==0)break;
            if(bytes.Length+count>limit)throw new InvalidDataException("Probe resource size limit");
            bytes.Write(buffer,0,count);
        }
        return(bytes.ToArray(),opened.FinalUri);
    }
    private static async Task PublicStationProbe()
    {
        try {
            var row=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2")).Stations.First(s=>s.Name==PublicStationName&&s.Playable);
            using var http=new ControlledHttp();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
            Uri uri=new(row.Address!);
            if(!uri.AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase)) {
                var opened=await http.Open(uri,timeout.Token);using var response=opened.Response;
                using var stream=await response.Content.ReadAsStreamAsync(timeout.Token);
                var prefix=new byte[65536];int length=0;
                while(length<prefix.Length) {
                    int count=await ControlledHttp.Read(stream,prefix.AsMemory(length),timeout.Token);
                    if(count==0)break;length+=count;
                }
                int headers=0;
                for(int i=0;i+3<length;i++)if(prefix[i]==255&&(prefix[i+1]&0xe0)==0xe0&&(prefix[i+1]&6)==2&&
                    (prefix[i+1]&0x18)!=8&&(prefix[i+2]>>4) is >0 and <15&&(prefix[i+2]&12)!=12)headers++;
                Assert(headers>2,"public MP3 stream contains MPEG Layer III frame headers");
                SaveNew("probe-results.json",new {passed=true,station=PublicStationName,stationId=row.Id,format=AudioFormat.Mp3.ToString(),mediaBytes=length,
                    headers,requests=http.Requests.Count,checks,audioDeviceUsed=false,publicStreams=true,fullUrlsStored=false});return;
            }
            for(int depth=0;depth<=3;depth++) {
                var resource=await PublicResource(http,uri,1048576,timeout.Token);
                var text=Encoding.UTF8.GetString(resource.Bytes).TrimStart('\ufeff');
                Assert(text.StartsWith("#EXTM3U"),"public station returns an HLS playlist");
                var lines=text.Split('\n').Select(x=>x.Trim()).Where(x=>x.Length>0).ToArray();
                int master=Array.FindIndex(lines,x=>x.StartsWith("#EXT-X-STREAM-INF:"));
                if(master>=0) {
                    if(master+1>=lines.Length||lines[master+1].StartsWith('#'))throw new InvalidDataException("Invalid variant");
                    uri=new(resource.Basis,lines[master+1]);continue;
                }
                if(lines.Any(x=>x.StartsWith("#EXT-X-KEY:")&&!x.Contains("METHOD=NONE")))
                    throw new InvalidDataException("Encrypted stream is outside this probe");
                var map=lines.FirstOrDefault(x=>x.StartsWith("#EXT-X-MAP:"));
                AudioFormat format;int mediaBytes;
                if(map is not null) {
                    var match=Regex.Match(map,"URI=\"([^\"]+)\"");
                    if(!match.Success)throw new InvalidDataException("Invalid map");
                    var init=await PublicResource(http,new(resource.Basis,match.Groups[1].Value),1048576,timeout.Token);
                    Assert(init.Bytes.Length>=8&&Encoding.ASCII.GetString(init.Bytes,4,4) is "ftyp" or "moov","public HLS init contains an MP4 box");
                    format=AudioFormat.HlsFragmentedMp4;mediaBytes=init.Bytes.Length;
                } else {
                    var segment=lines.FirstOrDefault(x=>!x.StartsWith('#'))??throw new InvalidDataException("No segment");
                    var media=await PublicResource(http,new(resource.Basis,segment),16777216,timeout.Token);
                    Assert(media.Bytes.Length>376&&media.Bytes[0]==0x47&&media.Bytes[188]==0x47&&media.Bytes[376]==0x47,"public HLS media contains MPEG-TS sync bytes");
                    format=AudioFormat.HlsTransportStream;mediaBytes=media.Bytes.Length;
                }
                SaveNew("probe-results.json",new {passed=true,station=PublicStationName,stationId=row.Id,format=format.ToString(),mediaBytes,depth,requests=http.Requests.Count,
                    checks,audioDeviceUsed=false,publicStreams=true,fullUrlsStored=false});return;
            }
            throw new InvalidDataException("Playlist nesting limit");
        } catch(Exception error) {
            SaveNew("probe-failure.json",AudioFailure.Capture(0,"public-format-probe",error));
            throw new InvalidOperationException("Station format probe failed; see safe probe-failure.json");
        }
    }
    private static async Task PublicStationOutput()
    {
        var run=Directory.GetParent(lab)!.FullName;
        var probePath=new[]{"probe/probe-results.json","probe-verified/probe-results.json"}.Select(p=>Path.Combine(run,p)).Single(File.Exists);
        using var probe=JsonDocument.Parse(File.ReadAllBytes(probePath));
        var format=Enum.Parse<AudioFormat>(probe.RootElement.GetProperty("format").GetString()!);
        var stationName=probe.RootElement.GetProperty("station").GetString()!;
        var stationId=probe.RootElement.GetProperty("stationId").GetString()!;
        var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
        var settings=new DesktopSettingsStore(Path.Combine(lab,"settings"));
        settings.Save(new DesktopSettings(1,.05,SelectionMode.Manual,[]));
        WaveOutPcmOutput? output=null;MixedAudioPlayer? player=null;
        var vm=LabModel(root,p=>LabSession(p,resolve=> {
            output=new WaveOutPcmOutput();
            try {return player=new MixedAudioPlayer(native,manifest,resolve,output);}
            catch {output.Dispose();throw;}
        }),settings);
        try {
            await vm.InitializeAsync();vm.Selected=vm.Visible.Single(s=>s.Entry.Id==stationId);
            vm.FavoriteCommand.Execute(null);await Until(()=>!vm.Busy);
            vm.Format=format;await Until(()=>!vm.Busy);Assert(vm.Error.Length==0,"probed stream format selected before playback");
            var watch=Stopwatch.StartNew();vm.TuneCommand.Execute(null);await Until(()=>!vm.Busy);
            while(watch.Elapsed.TotalSeconds<20) {
                if(player?.LastFailure is not null)throw new InvalidOperationException("Station failed before retry");
                await vm.TickAsync();
                if(vm.Error.Length>0)throw new InvalidOperationException("Station playback failed; see safe journal");
                await Task.Delay(20);
            }
            Assert(player?.Capture is {Frames:>1000,NonzeroSamples:>0},"public station decoded nonzero PCM");
            Assert(player!.Status.StartedSessions==1,"only one decoder session started");
            var playing=player.MixedCapture;
            SaveNew("station-before-stop.json",new {pcm=player.Capture,mixed=playing,output=output!.Status});
            Assert(playing.Mixer.SourceReady,"radio PCM reached the reception mixer");
            Assert(!playing.Mixer.Transitioning&&playing.Mixer.RadioGain>0&&playing.Mixer.RadioGain<=.05,"radio transition completed at 5 percent gain");
            Assert(playing.Peak<=.100001,"combined radio and transition-noise peak remains within its sum bound");
            var before=output!.Status;
            vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);await Task.Delay(300);
            Assert(output.Status.PendingBuffers==0&&player.Status.ActiveGeneration is null&&!player.MixedCapture.Mixer.Running,"station Stop clears output and decoder");
            long submitted=output.Status.SubmittedBuffers;await Task.Delay(200);
            Assert(output.Status.SubmittedBuffers==submitted,"no station buffers after Stop");
            await vm.CloseAsync();Assert(output.Status.Closed,"station close releases device");
            int reopened=0;
            var restarted=LabModel(root,p=>LabSession(p,_=> {reopened++;throw new InvalidOperationException("Restart must remain silent");}),settings);
            await restarted.InitializeAsync();await restarted.TickAsync();restarted.Filter="Избранное";await restarted.FilterAsync();
            Assert(restarted.Volume==5&&restarted.Current is {Playback:PlaybackState.Stopped,PlayRequested:false}&&reopened==0&&restarted.Visible.Any(s=>s.Entry.Id==stationId),"restart after physical playback restores preferences without opening audio");
            await restarted.CloseAsync();
            SaveNew("station-results.json",new {passed=true,station=stationName,format=format.ToString(),seconds=watch.Elapsed.TotalSeconds,
                appVolume=.05,checks,pcm=player.Capture,mixedBeforeStop=playing,beforeStop=before,afterClose=output.Status,
                publicStreams=true,humanListening="unconfirmed",systemVolumeChanged=false,systemRoutingChanged=false});
        } catch(Exception error) {
            SaveNew("station-failure.json",player?.LastFailure??AudioFailure.Capture(0,"public-output-check",error));
            throw new InvalidOperationException("Public station check failed; see safe station-failure.json");
        } finally {
            await vm.CloseAsync();
            if(output is not null)SaveNew("station-final-state.json",new {output=output.Status,decoder=player?.Status,mixed=player?.MixedCapture});
        }
    }
}
