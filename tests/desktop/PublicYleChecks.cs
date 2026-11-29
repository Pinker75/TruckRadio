using System.IO;
using System.Text;
using TruckRadio.Audio;
using TruckRadio.Data;

internal static partial class Program
{
    private static async Task PublicYleChecks()
    {
        var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
        var station=package.Stations.Single(s=>s.Name=="Yle Radio 1"&&s.Playable);
        var playlists=new List<object>();using var http=new ControlledHttp();using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var uri=new Uri(station.Address!);
        for(int depth=0;depth<3;depth++) {
            var bytes=await http.Bytes(uri,131072,limit.Token);
            var lines=Encoding.UTF8.GetString(bytes).Split('\n').Select(l=>l.Trim()).Where(l=>l.Length>0).ToArray();
            playlists.Add(new {depth,bytes=bytes.Length,tags=lines.Where(l=>l.StartsWith('#')).Select(l=>l.Split(':')[0]).Distinct().ToArray()});
            var master=Array.FindIndex(lines,l=>l.StartsWith("#EXT-X-STREAM-INF:"));
            if(master<0)break;
            uri=new Uri(uri,lines[master+1]);
        }
        SaveNew("yle-playlist-structure.json",new {station.Name,playlists,physicalAudio=false});
        await using var service=new AudioService(Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2"),Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json"),_=>new(new Uri(station.Address!),AudioFormat.Auto));
        await service.ApplyAsync(new(1,0,1,TruckRadio.Application.AudioActionKind.Play,station.Id,null,null,null));
        await Until(()=>service.LastFailure is not null||service.Capture is {Frames:>48000},12000);
        SaveNew("yle-production-decoder.json",new {failure=service.LastFailure,pcm=service.Capture,physicalAudio=false});
    }
}
