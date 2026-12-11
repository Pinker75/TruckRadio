using System.IO;
using System.Text.Json;
using System.Windows;
using TruckRadio.Telemetry;

namespace TruckRadio.Desktop;

public partial class App : System.Windows.Application
{
    public App() => RunDiagnostics.Install(Dispatcher);
    protected override void OnStartup(StartupEventArgs e)
    {
        UiText.Current.Configure(RunDiagnostics.DirectoryPath is {} diagnostic ? Path.Combine(diagnostic,"settings")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TruckRadio"));
        RunDiagnostics.Record("app-startup");
        base.OnStartup(e);
        // A packaged app uses its own folder; explicit laboratory launchers remain supported.
        if (e.Args.Length == 0) { Start(["--root", AppContext.BaseDirectory]); return; }
        Start(e.Args);
    }
    private void Start(string[] args)
    {
        // No scanning outside the explicitly supplied project root. Launcher always supplies it.
        bool smoke = args.Length == 3 && args[2] == "--smoke";
        bool waiting=args.Length==5&&args[2]=="--wait-ets2"&&args[3]=="--ets2-arrays";
        bool pilot=(args.Length==6||args.Length==8&&args[6]=="--ets2-arrays")&&args[2]=="--ets2-pid"&&args[4]=="--ets2-session";
        if ((args.Length != 2 && !smoke&&!pilot&&!waiting) || args[0] != "--root" || !Path.IsPathFullyQualified(args[1])) {
            MessageBox.Show(UiText.Current.Translate("Запустите TruckRadio.exe из полной папки программы."), "TruckRadio"); Shutdown(2); return;
        }
        TelemetryEndpoint? endpoint=null;PilotProcess? process=null;
        string[]? arrays=waiting?args[4].Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries):pilot&&args.Length==8?args[7].Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries):null;
        if(waiting&&(arrays!.Length is <1 or >64||arrays.Distinct(StringComparer.Ordinal).Count()!=arrays.Length)){Shutdown(2);return;}
        if(pilot) {
            try {
                if(!int.TryParse(args[3],out var pid)||pid<=0||!Guid.TryParseExact(args[5],"N",out var session)||session==Guid.Empty||arrays is not null&&(arrays.Length is <1 or >64||arrays.Distinct(StringComparer.Ordinal).Count()!=arrays.Length))throw new InvalidDataException("Invalid pilot endpoint or geography");
                process=new(pid);endpoint=new(pid,session);
            } catch {
                MessageBox.Show(UiText.Current.Translate("Не удалось подтвердить текущий сеанс ETS2. Запустите пилот повторно после загрузки игры."),"TruckRadio");Shutdown(2);return;
            }
        }
        var root = Path.GetFullPath(args[1]);
        bool preparedSmoke = smoke && Directory.Exists(Path.Combine(root, "data/map-profiles"));
        var vm = new RadioViewModel(root, liveEndpoint:endpoint, liveAvailable:process is null?null:process.Available,
            liveArrays:arrays, autoConnect:!pilot&&(!smoke||preparedSmoke), discovery:preparedSmoke||RunDiagnostics.AudioBlocked ? () => null : null);
        var window = new MainWindow { DataContext = vm, IsEnabled = !smoke,
            Icon=System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/TruckRadio.ico")) }; MainWindow = window;
        window.Closed += (_, _) => RunDiagnostics.Record("window-closed");
        window.Loaded += async (_, _) => {
            RunDiagnostics.Record("window-loaded");
            await vm.InitializeAsync();
            if (smoke) {
                using var ownProcess=System.Diagnostics.Process.GetCurrentProcess();
                var nativeRuntimePaths=ownProcess.Modules.Cast<System.Diagnostics.ProcessModule>()
                    .Where(m=>m.ModuleName.Contains("_cor3",StringComparison.OrdinalIgnoreCase)||string.Equals(m.ModuleName,"coreclr.dll",StringComparison.OrdinalIgnoreCase))
                    .Select(m=>m.FileName).ToArray();
                bool nativeVerified=false;
                if(File.Exists(Path.Combine(args[1],"audio/audio-min-manifest.json"))) {
                    using var noise=TruckRadio.Audio.OriginalRadioNoise.Load(Path.Combine(args[1],"data/audio/local-radio"));
                    await using var decoder=new TruckRadio.Audio.AudioService(Path.Combine(args[1],"audio/vlc"),Path.Combine(args[1],"audio/audio-min-manifest.json"),_=>null);
                    nativeVerified=true;
                }
                var geography = vm.LoadedMap;
                bool countryFilesVerified=false;
                bool russiaCoordinatesVerified=false;
                if (!preparedSmoke) {
                    var catalog=TruckRadio.Data.CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
                    if(!Directory.Exists(Path.Combine(root,TruckRadio.Data.CountryCatalogs.RelativePath))&&File.Exists(Path.Combine(root,TruckRadio.Data.TransmitRadioAddition.RelativePath)))
                        catalog=catalog.WithTransmit(TruckRadio.Data.TransmitRadioAddition.Load(Path.Combine(root,TruckRadio.Data.TransmitRadioAddition.RelativePath),catalog));
                    var preset=TruckRadio.Data.GeographyPreset.Load(Path.Combine(root,TruckRadio.Data.GeographyPreset.RelativePath),catalog);
                    catalog=TruckRadio.Data.CountryCatalogs.AttachIfPresent(root,catalog);
                    geography=catalog.CreateMap(preset.ProfileId,preset.ArrayIds);
                    countryFilesVerified=catalog.HasCountries;
                    if(!countryFilesVerified) {
                        geography=TruckRadio.Data.KazakhstanGeographyAddition.Load(Path.Combine(root,TruckRadio.Data.KazakhstanGeographyAddition.RelativePath),catalog).Apply(geography);
                        geography=TruckRadio.Data.KyrgyzstanGeographyAddition.Load(Path.Combine(root,TruckRadio.Data.KyrgyzstanGeographyAddition.RelativePath),catalog).Apply(geography);
                        geography=TruckRadio.Data.CentralAsiaGeographyCorrection.Load(Path.Combine(root,TruckRadio.Data.CentralAsiaGeographyCorrection.RelativePath),catalog).Apply(geography);
                        var russia=TruckRadio.Data.RussiaCoordinatesCorrection.Load(Path.Combine(root,TruckRadio.Data.RussiaCoordinatesCorrection.RelativePath),catalog);
                        geography=russia.Apply(geography);
                        russiaCoordinatesVerified=russia.Cities.Count==64&&russia.Cities.All(p=>geography.Cities.Any(c=>c.Id==p.Key&&c.X==p.Value.X&&c.Z==p.Value.Z));
                    }
                }
                var cities = geography?.Cities ?? [];
                int centralAsiaEmittingCenters=cities.Count(c=>c.RegionId is "ets2:region:tajikistan" or "ets2:region:turkmenistan" or "ets2:region:uzbekistan");
                int geographyCityCount=cities.Count,kazakhstanEmittingCenters=cities.Count(c=>c.RegionId=="ets2:region:kazakhstan");
                int kyrgyzstanEmittingCenters=cities.Count(c=>c.RegionId=="ets2:region:kyrgyzstan");
                int icelandEmittingCenters=cities.Count(c=>c.RegionId=="ets2:region:iceland");
                int stationCount=geography?.Stations.Count??0,playableStations=geography?.Stations.Count(s=>s.Playable)??0;
                bool preparedProfileLoaded=geography is { SilenceOutsideCoverage:true } && geographyCityCount>0;
                bool darkOnlyVerified=window.FindName("ThemeToggle") is null&&
                    ((System.Windows.Media.SolidColorBrush)Resources["CanvasBrush"]).Color==(System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#151B23");
                var narrow=TruckRadio.Domain.ReceptionCalculator.Evaluate(Math.Sqrt(.125+.15),1,1,.5);
                var mono=TruckRadio.Domain.ReceptionCalculator.Evaluate(Math.Sqrt(.20+.15),1,1,.5);
                var lost=TruckRadio.Domain.ReceptionCalculator.Evaluate(Math.Sqrt(.90+.15),1,1,.99);
                bool receptionProfileVerified=Math.Abs(narrow.StereoWidth-.5)<1e-12&&mono.StereoWidth<1e-12&&lost.PlayerGain==0;
                bool geographyVerified=preparedSmoke?preparedProfileLoaded:
                    countryFilesVerified||kyrgyzstanEmittingCenters==6&&centralAsiaEmittingCenters==40&&geographyCityCount==2117&&russiaCoordinatesVerified;
                var passed = vm.Ready && vm.Current?.Playback == TruckRadio.Application.PlaybackState.Stopped && window.IsVisible&&receptionProfileVerified&&darkOnlyVerified&&geographyVerified;
                var result = new {
                    passed, processId = Environment.ProcessId, title = window.Title, visible = window.IsVisible,
                    startupMode = "Manual/Stop", audioDeviceUsed = false, catalogReady = vm.Ready,nativeVerified,
                    geographyCityCount,kazakhstanEmittingCenters,kyrgyzstanEmittingCenters,centralAsiaEmittingCenters,
                    icelandEmittingCenters,stationCount,playableStations,preparedProfileLoaded,
                    russiaCoordinatesVerified,countryFilesVerified,receptionProfileVerified,darkOnlyVerified,runtimeVersion=Environment.Version.ToString(),
                    runtimeDirectory=System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(),nativeRuntimePaths
                };
                RunDiagnostics.Record("catalog-ready", details: passed.ToString());
                if (RunDiagnostics.Active) RunDiagnostics.WriteNewResult(result);
                else File.WriteAllText(Path.Combine(args[1], "lab/stage4c/startup-smoke.json"), JsonSerializer.Serialize(result) + "\n");
                if (!passed) Environment.ExitCode = 2;
                RunDiagnostics.Record("close-requested");
                window.Close();
            }
        };
        window.Show();
    }
}
