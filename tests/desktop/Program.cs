using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Data;
using TruckRadio.Desktop;
using TruckRadio.Domain;
using SelectionMode = TruckRadio.Application.SelectionMode;

internal static partial class Program
{
    private static readonly List<string> checks = [];
    private static string root = "", lab = "";
    [STAThread]
    public static int Main(string[] args)
    {
        root = Path.GetFullPath(args[0]); lab = Path.Combine(root, "lab/stage4c");
        if(args.Length==4&&args[2]=="--radio-hud")lab=Path.GetFullPath(args[3]);
        if(args.Length==4&&args[2].StartsWith("--stage7-",StringComparison.Ordinal)) {
            lab=Path.GetFullPath(args[3]);
            if(!lab.StartsWith(Path.GetFullPath(Path.Combine(root,"lab/stage7-tests"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return 2;
        }
        if(args.Length==4&&args[2]=="--source-isolation-run") {
            lab=Path.GetFullPath(args[3]);
            if(!lab.StartsWith(Path.GetFullPath(Path.Combine(root,"lab/stage6-source-isolation"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return 2;
        }
        if(args.Length==4&&args[2] is "--kazakhstan-run" or "--transmit-public") {
            lab=Path.GetFullPath(args[3]);
            if(!lab.StartsWith(Path.GetFullPath(Path.Combine(root,"lab/geography-kazakhstan"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return 2;
        }
        if(args.Length==4&&args[2]=="--original-audio-run") {
            lab=Path.GetFullPath(args[3]);
            if(!lab.StartsWith(Path.GetFullPath(Path.Combine(root,"lab/stage18-original-audio"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return 2;
        }
        if(args.Length==4&&args[2]=="--station-order-run") {
            lab=Path.GetFullPath(args[3]);
            if(!lab.StartsWith(Path.GetFullPath(Path.Combine(root,"lab/stage17-station-order"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return 2;
        }
        if(args.Length==4&&args[2]=="--noise-flicker-run") {
            lab=Path.GetFullPath(args[3]);
            if(!lab.StartsWith(Path.GetFullPath(Path.Combine(root,"lab/stage13-noise-flicker"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return 2;
        }
        if(args.Length==4&&args[2]=="--japan-run") {
            lab=Path.GetFullPath(args[3]);
            if(!lab.StartsWith(Path.GetFullPath(Path.Combine(root,"lab/stage12-japan-correction"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return 2;
        }
        if(args.Length==4&&args[2]=="--gamewait-run") {
            lab=Path.GetFullPath(args[3]);
            if(!lab.StartsWith(Path.GetFullPath(Path.Combine(root,"lab/stage11-game-wait"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return 2;
        }
        if(args.Length==4&&args[2].StartsWith("--stability-",StringComparison.Ordinal)) {
            lab=Path.GetFullPath(args[3]);
            if(!lab.StartsWith(Path.GetFullPath(Path.Combine(root,"lab/stage4e-stability/runs"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return 2;
        }
        if(args.Length==4&&args[2]=="--desktop-run") {
            lab=Path.GetFullPath(args[3]);
            if(!lab.StartsWith(Path.GetFullPath(Path.Combine(root,"lab/stage4d-settings"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return 2;
        }
        if(args.Length==4&&args[2] is "--geography-run" or "--geography-visual") {
            lab=Path.GetFullPath(args[3]);
            if(!lab.StartsWith(Path.GetFullPath(Path.Combine(root,"lab/stage7-geography"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return 2;
        }
        if(args.Length==4&&args[2] is "--controls-run" or "--controls-visual") {
            lab=Path.GetFullPath(args[3]);
            if(!lab.StartsWith(Path.GetFullPath(Path.Combine(root,"lab/stage8-controls"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return 2;
        }
        if(args.Length==4&&args[2] is "--appearance-run" or "--appearance-visual") {
            lab=Path.GetFullPath(args[3]);
            if(!lab.StartsWith(Path.GetFullPath(Path.Combine(root,"lab/stage9-windows-themes"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return 2;
        }
        if(args.Length==4&&args[2] is "--stations-run" or "--stations-visual") {
            lab=Path.GetFullPath(args[3]);
            if(!lab.StartsWith(Path.GetFullPath(Path.Combine(root,"lab/stage10-signal-stations"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return 2;
        }
        if(args.Length==4&&args[2].StartsWith("--audio-diagnostic",StringComparison.Ordinal)) {
            lab=Path.GetFullPath(args[3]);
            if(!lab.StartsWith(Path.GetFullPath(Path.Combine(root,"lab/stage4c-audio/runs"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) {
                Console.Error.WriteLine("Audio diagnostic evidence must stay in the prepared run directory");return 2;
            }
        }
        RunDiagnostics.Install(Dispatcher.CurrentDispatcher);
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/TruckRadio.Desktop;component/Theme.xaml", UriKind.Relative) });
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        int code = 0;
        Dispatcher.CurrentDispatcher.BeginInvoke(async () => {
            try {
                if(args.Length==4&&args[2]=="--radio-hud") {await RadioHudChecks();SaveNew("hud-results.json",new{passed=true,checks,liveGame=false});}
                else if(args.Length==4&&args[2]=="--stage7-logs") {Stage7LogChecks();await AppearanceSettingsChecks();SaveNew("results.json",new{passed=true,checks});}
                else if(args.Length==4&&args[2]=="--stage7-load")await Stage7Load(new Uri(args[1]));
                else if(args.Length==4&&args[2]=="--stage7-memory")await Stage7Memory(new Uri(args[1]));
                else if(args.Length==4&&args[2]=="--stage7-public")await Stage7Public();
                else if(args.Length==4&&args[2]=="--stage7-russia-coordinates") {await RussiaCoordinatesChecks();await CentralAsiaChecks();await KyrgyzstanChecks();await ExpandedGeographyChecks();await TransmitChecks();SaveNew("results.json",new{passed=true,checks,physicalAudio=false,liveGame=false});}
                else if(args.Length==4&&args[2]=="--stage7-central-asia") {PopulationRadiusChecks();await CentralAsiaChecks();await KyrgyzstanChecks();await KazakhstanChecks();await ExpandedGeographyChecks();await TransmitChecks();SaveNew("results.json",new{passed=true,checks,physicalAudio=false,liveGame=false});}
                else if(args.Length==4&&args[2]=="--stage7-kyrgyzstan") {await KyrgyzstanChecks();await DarkWindowsWithoutActivation(new Uri(args[1]));await KazakhstanChecks();await GameWaitChecks();await ExpandedGeographyChecks();await TransmitChecks();SaveNew("results.json",new{passed=true,checks,physicalAudio=false,liveGame=false});}
                else if(args.Length==4&&args[2]=="--stage7-latency")await Stage7Latency(new Uri(args[1]));
                else if(args.Length==4&&args[2]=="--stage7-recovery") {await StabilityQuick(new Uri(args[1]));await AutoRecoveryWindowChecks(new Uri(args[1]));SaveNew("results.json",new{passed=true,checks,physicalAudio=false,liveGame=false});}
                else if(args.Length==4&&args[2]=="--source-isolation-run") {await SourceIsolationChecks();await GameWaitChecks();SaveNew("source-isolation-suite.json",new{passed=true,checks,physicalAudio=false,liveGame=false});}
                else if(args.Length==4&&args[2]=="--kazakhstan-run") {PopulationRadiusChecks();await KazakhstanChecks();await TransmitChecks();await GameWaitChecks();await ExpandedGeographyChecks();await JapanCorrectionChecks();SaveNew("kazakhstan-suite.json",new{passed=true,checks,physicalAudio=false,liveGame=false});}
                else if(args.Length==4&&args[2]=="--transmit-public")await TransmitPublicCheck();
                else if(args.Length==4&&args[2]=="--original-audio-run") {OriginalAudioChecks();await NoiseFlickerChecks();await AudioDiagnosticsSilent(new Uri(args[1]));SaveNew("original-audio-results.json",new{passed=true,checks,physicalAudio=false,liveGame=false});}
                else if(args.Length==4&&args[2]=="--station-order-run") {await StationOrderChecks();await SignalStationsChecks();await NoiseFlickerChecks();SaveNew("station-order-results.json",new{passed=true,checks,physicalAudio=false,liveGame=false});}
                else if(args.Length==4&&args[2]=="--noise-flicker-run")await NoiseFlickerChecks();
                else if(args.Length==4&&args[2]=="--japan-run")await JapanCorrectionChecks();
                else if(args.Length==4&&args[2]=="--gamewait-run")await GameWaitChecks();
                else if(args.Length==4&&args[2]=="--stations-run")await SignalStationsChecks();
                else if(args.Length==4&&args[2]=="--stations-visual")await SignalStationsVisual(new Uri(args[1]));
                else if(args.Length==4&&args[2]=="--appearance-run")await AppearanceSettingsChecks();
                else if(args.Length==4&&args[2]=="--appearance-visual")await AppearanceWindowChecks(new Uri(args[1]));
                else if(args.Length==4&&args[2]=="--controls-run")await CompactControlsChecks();
                else if(args.Length==4&&args[2]=="--controls-visual")await CompactControlsVisual();
                else if(args.Length==4&&args[2]=="--geography-run")await ExpandedGeographyChecks();
                else if(args.Length==4&&args[2]=="--geography-visual")await ExpandedGeographyVisual();
                else if(args.Length==4&&args[2]=="--stability-quick")await StabilityQuick(new Uri(args[1]));
                else if(args.Length==4&&args[2]=="--stability-soak")await StabilitySoak(new Uri(args[1]));
                else if(args.Length==4&&args[2]=="--stability-live")await StabilityLive();
                else if(args.Length==4&&args[2]=="--audio-diagnostic-silent")await AudioDiagnosticsSilent(new Uri(args[1]));
                else if(args.Length==4&&args[2]=="--audio-diagnostic-recovery") {await PilotChecks();await AutoRecoveryWindowChecks(new Uri(args[1]));SaveNew("recovery-results.json",new {passed=true,checks});}
                else if(args.Length==4&&args[2]=="--audio-diagnostic-auto-public")await PublicAutoFormatChecks();
                else if(args.Length==4&&args[2]=="--audio-diagnostic-yle-public")await PublicYleChecks();
                else if(args.Length==4&&args[2]=="--audio-diagnostic-output")await AudioDiagnosticsOutput(new Uri(args[1]));
                else if(args.Length==4&&args[2]=="--audio-diagnostic-tone")await AudioDiagnosticsPureTone();
                else if(args.Length==4&&args[2]=="--audio-diagnostic-probe")await PublicStationProbe();
                else if(args.Length==4&&args[2]=="--audio-diagnostic-station")await PublicStationOutput();
                else if(args.Length==4&&args[2]=="--audio-diagnostic-settings-write")await SettingsProcessCheck(false);
                else if(args.Length==4&&args[2]=="--audio-diagnostic-settings-read")await SettingsProcessCheck(true);
                else if (args.Length == 2 && args[1] == "--startup-check") await StartupOnly();
                else if (args.Length > 2 && args[2] == "--visual") await VisualOnly();
                else await Check(new Uri(args[1]));
            }
            catch (Exception e) { RunDiagnostics.Record("test-failure", e); Console.Error.WriteLine(e); code = 1; }
            finally { Console.WriteLine("CHECKS COMPLETE; closing WPF harness"); app.Shutdown(code); }
        });
        return app.Run();
    }
    // Explicit diagnostic access for old synthetic/manual fixtures. Production callers default to geographic gating.
    private static RadioSession LabSession(CatalogPackage package,Func<Func<string,AudioSource?>,IAudioPlayer> factory,
        IReadOnlyDictionary<string,AudioFormat>? verifiedFormats=null,TruckRadio.Telemetry.TelemetryEndpoint? endpoint=null,
        Func<bool>? sourceAvailable=null,Func<long>? milliseconds=null,Func<GameConnection?>? discover=null,Func<int,int>? chooseStation=null)
        =>new(package,factory,verifiedFormats,endpoint,sourceAvailable,milliseconds,discover,chooseStation??(_=>0));
    private static RadioViewModel LabModel(string root,Func<CatalogPackage,RadioSession>? sessionFactory=null,DesktopSettingsStore? settingsStore=null,
        TruckRadio.Telemetry.TelemetryEndpoint? liveEndpoint=null,Func<bool>? liveAvailable=null,IReadOnlyList<string>? liveArrays=null)
        =>new(root,sessionFactory,settingsStore,liveEndpoint,liveAvailable,liveArrays,diagnosticAccess:true);
    private static void Assert(bool value, string name) { if (!value) throw new InvalidOperationException(name); checks.Add(name); Console.WriteLine("PASS " + name); }
    private static async Task Until(Func<bool> condition, int timeout = 5000)
    {
        var watch = Stopwatch.StartNew(); while (!condition()) { if (watch.ElapsedMilliseconds > timeout) throw new TimeoutException("Condition timeout"); await Task.Delay(10); }
    }
    private static async Task Check(Uri origin)
    {
        var package = CatalogPackage.Load(Path.Combine(root, "data/catalogs/ets2"));
        Assert(package.Stations.Count == 2111 && package.Arrays.Count > 20, "original local package loaded in C#");
        using (var cases = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(lab, "package-cases.json")))) foreach (var row in cases.RootElement.EnumerateArray()) {
            bool valid = true; try { CatalogPackage.Load(row.GetProperty("path").GetString()!); } catch (InvalidDataException) { valid = false; }
            Assert(valid == row.GetProperty("valid").GetBoolean(), "package gate " + row.GetProperty("name").GetString());
        }
        foreach (var profile in new[] { "ets2:profile:dlc", "ets2:profile:quper-260" }) {
            var map = package.CreateMap(profile, ["ets2:array:cities_fr"]);
            Assert(map.Cities.Count == 26 && map.ProfileId == profile, "explicit geography " + profile);
        }
        foreach (var arrays in new[] { new[] { "missing" }, new[] { "ets2:array:cities_fr", "ets2:array:cities_fr" } }) {
            bool rejected = false; try { package.CreateMap("ets2:profile:dlc", arrays); } catch (ArgumentException) { rejected = true; }
            Assert(rejected, "invalid array selection rejected");
        }
        var fake = new FakePlayer(); int creations = 0;
        await using (var session = LabSession(package, _ => { creations++; return fake; })) {
            Assert(session.State.Playback == PlaybackState.Stopped && session.Map.Cities.Count == 0 && creations == 0, "startup stopped with no audio device or implicit geography");
            await session.DispatchAsync(new SetVolume(.05));
            var rows = package.Stations.Where(s => s.Playable && s.RegionId == "ets2:region:france").Take(2).ToArray();
            Assert(rows.Length == 2, "two French station fixtures selected without network");
            var a = await session.DispatchAsync(new SelectManual(rows[0].Id));
            var b = await session.DispatchAsync(new SelectManual(rows[1].Id));
            fake.Feedback.Enqueue(new(a.Generation, AudioFeedbackKind.Playing));
            var state = await session.DispatchAsync(new Tick());
            Assert(state.StationId == rows[1].Id && state.Generation == b.Generation && state.Playback == PlaybackState.Buffering, "late callback cannot restore prior station");
            fake.Feedback.Enqueue(new(b.Generation, AudioFeedbackKind.Playing)); await session.DispatchAsync(new Tick());
            var before = fake.Actions.Count; await session.FavoriteAsync(rows[1]);
            Assert(session.Map.Favorites[rows[1].RegionId] == rows[1].Id && fake.Actions.Count == before && session.State.Playback == PlaybackState.Playing, "favorite does not interrupt current audio");
            var stopped = await session.DispatchAsync(new Stop()); fake.Feedback.Enqueue(new(b.Generation, AudioFeedbackKind.Playing));
            var after = await session.DispatchAsync(new Tick());
            Assert(after.Playback == PlaybackState.Stopped && after.Generation == stopped.Generation && !after.PlayRequested, "late callback after Stop remains stopped");
            await session.PrepareAsync("ets2:profile:quper-260", ["ets2:array:cities_fr"]);
            await session.DispatchAsync(new SetAuto()); await session.DispatchAsync(new Play());
            var city = session.Map.Cities[0]; var position = new WorldPosition(city.X, city.Z);
            for (int i = 0; i < 3; i++) await session.ReplayAsync(position);
            Assert(session.State.Mode == SelectionMode.Auto && session.State.StationId == rows[1].Id, "Auto replay honors regional favorite");
            for (int i = 0; i < 3; i++) await session.ReplayAsync(new(1_000_000, 1_000_000));
            Assert(session.State.Connection == ConnectionState.Driving && session.State.Q > 1 && session.State.StationId is not null, "unknown city retains nearest zone with original weak reception");
            await session.DispatchAsync(new SetManual());
            Assert(session.State.Mode == SelectionMode.Manual && !session.State.PlayRequested, "Manual cancels pending Auto playback");
            await session.SetFormatAsync(AudioFormat.Aac);
            Assert(session.State.Playback == PlaybackState.Stopped && session.Format == AudioFormat.Aac, "format change stops playback");
            await session.PrepareAsync("ets2:profile:dlc", []);
            Assert(session.State.Playback == PlaybackState.Stopped && session.Map.Cities.Count == 0, "profile change clears geography and stays stopped");
        }
        Assert(fake.Disposals == 1, "session disposes owned player once");

        var vmFake = new FakePlayer();
        var vm = LabModel(root, p => LabSession(p, _ => vmFake));
        await vm.InitializeAsync();
        var window = new MainWindow { DataContext = vm, ShowActivated = false };
        window.Show(); await Task.Delay(100);
        var catalogue=window.OpenPanel(PlayerPanel.Catalog);
        Assert(vm.Ready && vm.Current?.Playback == PlaybackState.Stopped && !vm.AutoCommand.CanExecute(null), "WPF starts with Auto gated by explicit geography");
        vm.Format=AudioFormat.Mp3;await Until(()=>!vm.Busy);
        Assert(!vm.TuneCommand.CanExecute(null), "no station selection disables Tune");
        vm.Search = "zzzz-no-match-123"; await vm.FilterAsync(); Assert(vm.Visible.Count == 0, "empty search result is safe");
        vm.Search = ""; await vm.FilterAsync(); vm.Selected = vm.Visible[0];
        vm.FavoriteCommand.Execute(null); await Until(() => !vm.Busy);
        vm.Filter = "Избранное"; await vm.FilterAsync(); Assert(vm.Visible.Count == 1 && vm.Visible[0].Favorite, "WPF favorites filter");
        vm.Filter = "Доступные по координатам"; await vm.FilterAsync(); await Until(()=>vm.Visible.Count==0); Assert(vm.Visible.Count == 0, "no invented availability without coordinates");
        vm.Filter = "Все станции"; await vm.FilterAsync(); vm.Selected = vm.Visible[0];
        vm.ApplyMapCommand.Execute(null); await Until(() => !vm.Busy);
        Assert(vm.AutoCommand.CanExecute(null) && vm.Geography.Contains("не проверена"), "WPF applied arrays visibly unverified");
        int activations = 0; window.Activated += (_, _) => activations++;
        vm.Selected = vm.Visible[0]; vm.TuneCommand.Execute(null); await Until(() => !vm.Busy);
        vm.StopCommand.Execute(null); await Until(() => !vm.Busy);
        Assert(vm.Current?.Playback == PlaybackState.Stopped && activations == 0, "station updates and Stop do not activate window");
        var list = (ListBox)catalogue.FindName("StationsList");list.BringIntoView(); catalogue.UpdateLayout();
        var realized = Enumerable.Range(0, list.Items.Count).Count(i => list.ItemContainerGenerator.ContainerFromIndex(i) is not null);
        Assert(realized > 0 && realized < 100 && VirtualizingPanel.GetIsVirtualizing(list), "catalog list virtualization realizes fewer than 100 rows");
        SaveWindow(window, "window.png");
        window.Width = window.MinWidth; window.Height = window.MinHeight; window.UpdateLayout(); SaveWindow(window, "window-minimum.png");
        await vm.CloseAsync(); window.Close();
        Assert(vmFake.Disposals == 1, "WPF close releases session audio");

        var stressRoot = Path.Combine(lab, "stress");
        var stress = LabModel(stressRoot, p => LabSession(p, _ => new FakePlayer()));
        await stress.InitializeAsync(); Assert(stress.Ready && stress.Visible.Count > 15000, "15,380-entry stress package loaded");
        var stressWindow = new MainWindow { DataContext = stress, ShowActivated = false }; stressWindow.Show();
        var stressCatalogue=stressWindow.OpenPanel(PlayerPanel.Catalog);await Task.Delay(100);
        var searchTimes = new List<double>(); var commandTimes = new List<double>(); double maxGap = 0;
        var heartbeat = Stopwatch.StartNew(); double previous = heartbeat.Elapsed.TotalMilliseconds;
        var monitor = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(10) };
        monitor.Tick += (_, _) => { var n = heartbeat.Elapsed.TotalMilliseconds; maxGap = Math.Max(maxGap, n - previous); previous = n; }; monitor.Start();
        for (int i = 0; i < 30; i++) {
            stress.Search = i % 2 == 0 ? "Нагрузочная" : "001";
            int generation = stress.SearchGeneration;
            await Until(() => stress.CompletedSearchGeneration >= generation);
            searchTimes.Add(stress.LastSearchMilliseconds);
            var watch = Stopwatch.StartNew(); stress.StopCommand.Execute(null); await Until(() => !stress.Busy); commandTimes.Add(watch.Elapsed.TotalMilliseconds);
        }
        monitor.Stop();
        double P95(List<double> values) => values.Order().ElementAt((int)Math.Ceiling(values.Count * .95) - 1);
        Assert(P95(searchTimes) <= 300, "search p95 <=300 ms including debounce on stress catalog");
        Assert(P95(commandTimes) <= 100, "UI Stop acknowledgement p95 <=100 ms");
        Assert(maxGap <= 500, "dispatcher heartbeat has no gap over 500 ms during measured operations");
        stressCatalogue.UpdateLayout(); var stressList = (ListBox)stressCatalogue.FindName("StationsList");
        int stressRealized = Enumerable.Range(0, stressList.Items.Count).Count(i => stressList.ItemContainerGenerator.ContainerFromIndex(i) is not null);
        Assert(stressRealized < 100, "stress list stays virtualized");
        await stress.CloseAsync(); stressWindow.Close();
        await CheckRealAudio(package, origin);
        var missing = LabModel(Path.Combine(lab, "missing-root")); await missing.InitializeAsync();
        Assert(!missing.Ready && missing.Error.Length > 0 && !missing.PlayCommand.CanExecute(null), "missing catalog leaves visible error with playback disabled");
        await missing.CloseAsync();
        File.WriteAllText(Path.Combine(lab, "results.json"), JsonSerializer.Serialize(new {
            passed = true, checks, audioDeviceUsed = false, liveGame = false, publicStreams = false,
            machine = new { processors = Environment.ProcessorCount, os = Environment.OSVersion.VersionString, runtime = Environment.Version.ToString(), bit64 = Environment.Is64BitProcess },
            metrics = new { stressRecords = 15380, samples = searchTimes.Count, searchP95Ms = P95(searchTimes), commandP95Ms = P95(commandTimes), dispatcherMaxGapMs = maxGap, realizedRows = realized, stressRealizedRows = stressRealized }
        }, new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }
    private static async Task CheckRealAudio(CatalogPackage package, Uri origin)
    {
        MixedAudioPlayer? player = null; var sink = new SilentSink();
        var rows = package.Stations.Where(s => s.Playable).Take(2).ToArray();
        var session = LabSession(package, _ => player = new MixedAudioPlayer(Path.Combine(root, "lab/stage1/.tools/vlc-audio-min-v2"),
            Path.Combine(root, "lab/stage1/evidence/audio-min-manifest.json"), id => new(new Uri(origin, id == rows[0].Id ? "/tone/low" : "/tone/high"), AudioFormat.Mp3), origin, sink));
        await session.DispatchAsync(new SetVolume(.05)); await session.DispatchAsync(new SelectManual(rows[0].Id));
        async Task Pump(int ms) { var watch = Stopwatch.StartNew(); while (watch.ElapsedMilliseconds < ms) { await session.DispatchAsync(new Tick()); await Task.Delay(20); } }
        await Pump(5000);
        Assert(player?.Capture is { Frames: > 1000 } first && Math.Abs(first.FrequencyHz - 440) < 35, "desktop session real MP3 decoder 440 Hz through silent sink");
        await session.DispatchAsync(new SelectManual(rows[1].Id)); await Pump(5000);
        Assert(player?.Capture is { Frames: > 1000 } second && Math.Abs(second.FrequencyHz - 880) < 35, "desktop session switch decodes 880 Hz");
        await session.DispatchAsync(new Stop()); long frames = sink.Frames; await Pump(300);
        Assert(sink.Frames == frames && player!.Status.ActiveGeneration is null && !player.MixedCapture.Mixer.Running, "desktop Stop prevents later mixed PCM");
        await session.DispatchAsync(new SelectManual(rows[0].Id)); await session.DispatchAsync(new Stop()); await Pump(300);
        Assert(player!.Status.ActiveGeneration is null && !player.MixedCapture.Mixer.Running, "Stop before delayed decoder start stays stopped");
        await session.DispatchAsync(new SelectManual(rows[1].Id)); await session.DisposeAsync();
        Assert(sink.Disposals == 1 && player.Status.ActiveGeneration is null, "close during transition releases decoder and owned silent sink");
        File.WriteAllText(Path.Combine(lab, "audio-session.json"), JsonSerializer.Serialize(new { sink.Frames, sink.Resets, sink.Disposals, status = player.Status, audioDeviceUsed = false }) + "\n");
    }
    private static void SaveWindow(Window window, string name)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var drawing = background.RenderOpen()) drawing.DrawRectangle(window.Background, null, new Rect(0, 0, window.ActualWidth, window.ActualHeight));
        bitmap.Render(background); bitmap.Render(window);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(lab, name)); png.Save(output);
    }
    private static async Task VisualOnly()
    {
        var vm = LabModel(root, p => LabSession(p, _ => new FakePlayer())); await vm.InitializeAsync();
        var window = new MainWindow { DataContext = vm, ShowActivated = false }; window.Show(); await Task.Delay(100);
        SaveWindow(window, "window.png"); window.Width = window.MinWidth; window.Height = window.MinHeight;
        SaveWindow(window, "window-minimum.png"); await vm.CloseAsync(); window.Close();
    }
    private static async Task StartupOnly()
    {
        int audioFactories = 0;
        var vm = LabModel(root, p => LabSession(p, _ => { audioFactories++; return new FakePlayer(); }));
        var window = new MainWindow { DataContext = vm, ShowActivated = false, IsEnabled = false };
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => { RunDiagnostics.Record("window-closed"); closed.TrySetResult(); };
        RunDiagnostics.Record("test-window-show"); window.Show(); await vm.InitializeAsync();
        Assert(vm.Ready && vm.Current?.Playback == PlaybackState.Stopped, "diagnostic catalog ready and Stopped");
        RunDiagnostics.Record("catalog-ready"); await Task.Delay(500);
        Assert(audioFactories == 0 && vm.Error.Length == 0, "startup never requested audio factory");
        RunDiagnostics.Record("close-requested"); window.Close(); await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert(!window.IsVisible && !vm.Ready && audioFactories == 0, "normal Closing handler finished without audio");
        RunDiagnostics.WriteNewResult(new { passed = true, processId = Environment.ProcessId, audioFactories,
            audioDeviceUsed = false, playback = "Stopped", windowClosed = true, catalogReadyBeforeClose = true });
    }
    private sealed class FakePlayer : IBatchedAudioPlayer
    {
        public readonly List<AudioAction> Actions = []; public readonly Queue<AudioFeedback> Feedback = [];
        public int Disposals;
        public Task ApplyAsync(AudioAction action) { Actions.Add(action); return Task.CompletedTask; }
        public Task ApplyBatchAsync(IReadOnlyList<AudioAction> actions) { Actions.AddRange(actions); return Task.CompletedTask; }
        public Task FlushAsync() => Task.CompletedTask;
        public IReadOnlyList<AudioFeedback> DrainFeedback() { var result = Feedback.ToArray(); Feedback.Clear(); return result; }
        public AudioStatus Status => new(0, null, 0, 0, 0, 0, false);
        public PcmSnapshot? Capture => null;
        public ValueTask DisposeAsync() { Disposals++; return ValueTask.CompletedTask; }
    }
    private sealed class SilentSink : IPcmOutput
    {
        public long Frames; public int Resets, Disposals;
        public void Write(ReadOnlySpan<float> samples) => Interlocked.Add(ref Frames, samples.Length / 2);
        public void Reset() => Interlocked.Increment(ref Resets);
        public void Dispose() => Interlocked.Increment(ref Disposals);
    }
}
