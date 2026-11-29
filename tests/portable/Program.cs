using System.IO;
using System.Text.Json;
using System.Windows;
using TruckRadio.Audio;
using TruckRadio.Data;
using TruckRadio.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var root=Path.GetFullPath(args[0]);var results=Path.GetFullPath(args[1]);
        var checks=new List<string>();
        void Check(bool condition,string name) {if(!condition)throw new InvalidOperationException(name);checks.Add(name);}
        var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            int code=0;
            try {
                var catalog=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
                Check(catalog.Stations.Count>0&&catalog.Stations.Any(s=>s.RegionId=="ets2:region:france"),"Frozen catalog loads without upstream or project");
                var geography=GeographyPreset.Load(Path.Combine(root,GeographyPreset.RelativePath),catalog);
                Check(geography.ArrayIds.Count==53,"All 53 geography arrays load");
                Check(JapanGeographyCorrection.Load(Path.Combine(root,JapanGeographyCorrection.RelativePath),catalog) is not null,"Japan correction loads");
                using(var noise=OriginalRadioNoise.Load(Path.Combine(root,"data/audio/local-radio"))) {
                    noise.Geographic(out var l,out var r);noise.Transition(out var a,out var b);
                    Check(double.IsFinite(l+r+a+b),"Both original PCM effects verify and read samples");
                }
                await using(var audio=new AudioService(Path.Combine(root,"audio/vlc"),Path.Combine(root,"audio/audio-min-manifest.json"),_=>null)) {
                    Check(audio.LastFailure is null,"Packaged native decoder initializes without VLC installation or audio output");
                }
                var config=Path.Combine(results,"configuration");Directory.CreateDirectory(config);
                Check(GameDiscovery.Installation(config).Exe==PilotProcess.Exe,"Missing config preserves existing launcher installation");
                var configPath=Path.Combine(config,"ets2-connection.json");
                File.WriteAllText(configPath,JsonSerializer.Serialize(new {exePath=Path.Combine(config,"Игры с пробелами/eurotrucks2.exe"),logPath=Path.Combine(config,"Документы/game.log.txt")}));
                Check(GameDiscovery.Installation(config).Exe.StartsWith(config),"Explicit relocated Cyrillic game paths are respected");
                foreach(var invalid in new[]{"{}","{", "{\"exePath\":\"relative/eurotrucks2.exe\",\"logPath\":\"game.log.txt\"}"}) {
                    File.WriteAllText(configPath,invalid);bool rejected=false;
                    try {GameDiscovery.Installation(config);}catch(Exception e) when(e is IOException or InvalidDataException or JsonException or KeyNotFoundException){rejected=true;}
                    Check(rejected,"Invalid connection config rejected: "+invalid);
                }
                var vm=new RadioViewModel(root,autoConnect:true);
                try {
                    await vm.InitializeAsync();
                    Check(vm.Ready&&vm.Current is {PlayRequested:false},"Packaged view model starts ready without automatic audio");
                    await vm.TickAsync();
                    Check(!vm.Current!.PlayRequested,"Unconfigured portable game connection remains stopped");
                }finally {await vm.CloseAsync();}
                File.WriteAllText(Path.Combine(results,"probe.json"),JsonSerializer.Serialize(new {passed=true,checks,
                    runtime=System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(),
                    physicalAudio=false,liveGame=false},new JsonSerializerOptions {WriteIndented=true}));
            }catch(Exception error){Console.Error.WriteLine(error);code=1;}
            finally {app.Shutdown(code);}
        };
        return app.Run();
    }
}
