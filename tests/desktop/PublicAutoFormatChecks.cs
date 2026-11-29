using System.Diagnostics;
using System.IO;
using TruckRadio.Audio;
using TruckRadio.Application;
using TruckRadio.Data;
using TruckRadio.Desktop;

internal static partial class Program
{
    private static async Task PublicAutoFormatChecks()
    {
        var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));var hints=VerifiedStreamFormats.Load(root,package);
        var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
        var results=new List<object>();int decoded=0;
        var names=Environment.GetEnvironmentVariable("TRUCKRADIO_TEST_STATION") is {} chosen?new[]{chosen}:new[]{"Halloween Radio","Halloween Radio Oldies","SR P1"};
        foreach(var name in names) {
            var row=package.Stations.First(s=>s.Name==name&&s.Playable);
            AudioFormat? hint=hints.TryGetValue(row.Id,out var found)?found:null;
            await using var service=new AudioService(native,manifest,_=>new(new Uri(row.Address!),AudioFormat.Auto,hint));
            var watch=Stopwatch.StartNew();await service.ApplyAsync(new(1,0,1,AudioActionKind.Play,row.Id,null,null,null));
            await Until(()=>service.Capture is {Frames:>24000}||service.LastFailure is not null,10000);
            bool success=service.LastFailure is null&&service.Capture is {Frames:>24000,NonzeroSamples:>0};if(success)decoded++;
            results.Add(new {row.Name,row.Id,mode="Auto",verifiedHint=hint?.ToString(),decoded=success,pcm=service.Capture,failure=service.LastFailure,milliseconds=watch.Elapsed.TotalMilliseconds});
            await service.ApplyAsync(new(2,0,1,AudioActionKind.Stop,null,null,null,null));
        }
        SaveNew("public-auto-format-results.json",new {completed=true,decoded,total=results.Count,physicalAudio=false,publicStreams=true,results});
        var windowResults=new List<object>();int windowDecoded=0;
        MixedAudioPlayer? mixed=null;
        var vm=LabModel(root,p=>LabSession(p,resolve=>mixed=new MixedAudioPlayer(native,manifest,resolve,new SilentSink()),hints));
        try {
            await vm.InitializeAsync();
            foreach(var name in names) {
                vm.Selected=vm.Visible.First(s=>s.Entry.Name==name&&s.Entry.Playable);
                var watch=Stopwatch.StartNew();vm.TuneCommand.Execute(null);
                await Until(()=>!vm.Busy);
                while(watch.ElapsedMilliseconds<16000) {
                    await vm.TickAsync();
                    if(mixed?.LastFailure is not null||mixed?.Capture is {Frames:>24000} pcm&&pcm.Generation==vm.Current?.Generation)break;
                    await Task.Delay(50);
                }
                bool success=mixed?.LastFailure is null&&mixed?.Capture is {Frames:>24000,NonzeroSamples:>0} current&&current.Generation==vm.Current?.Generation;
                if(success)windowDecoded++;
                windowResults.Add(new {name,decoded=success,state=vm.Current,pcm=mixed?.Capture,failure=mixed?.LastFailure,milliseconds=watch.Elapsed.TotalMilliseconds});
                vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);
            }
        } finally {await vm.CloseAsync();}
        SaveNew("public-window-auto-results.json",new {decoded=windowDecoded,total=windowResults.Count,physicalAudio=false,publicStreams=true,results=windowResults});
        Assert(decoded==names.Length&&windowDecoded==names.Length,"requested public Auto streams decode both directly and through the window commands with the current generation");
    }
}
