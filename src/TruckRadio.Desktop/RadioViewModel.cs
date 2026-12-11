using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Data;
using TruckRadio.Domain;
using TruckRadio.Telemetry;

namespace TruckRadio.Desktop;

public sealed class StationRow(StationEntry entry,bool favorite,double? signal=null,bool playing=false):INotifyPropertyChanged
{
    public StationEntry Entry {get;}=entry;
    public bool Favorite {get;private set;}=favorite;
    public double? Signal {get;private set;}=signal;
    public bool IsPlaying {get;private set;}=playing;
    public string DisplayName=>IsPlaying?"Играет · "+Entry.Name:Entry.Name;
    public string PlayingStatus=>IsPlaying?"Сейчас играет":"";
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Update(bool favorite,double? signal,bool playing=false)
    {
        if(Favorite!=favorite){Favorite=favorite;foreach(var name in new[]{nameof(Favorite),nameof(FavoriteText),nameof(FavoriteHint)})PropertyChanged?.Invoke(this,new(name));}
        if(Signal!=signal){var text=SignalText;Signal=signal;PropertyChanged?.Invoke(this,new(nameof(Signal)));if(text!=SignalText)PropertyChanged?.Invoke(this,new(nameof(SignalText)));}
        if(IsPlaying!=playing){IsPlaying=playing;foreach(var name in new[]{nameof(IsPlaying),nameof(DisplayName),nameof(PlayingStatus)})PropertyChanged?.Invoke(this,new(name));}
    }
    public string Name => Entry.Name;
    public string Region => Entry.RegionName;
    public string FavoriteText => Favorite ? "Избранная" : "";
    public string FavoriteHint=>Favorite?"Убрать из избранного":"Добавить в избранное";
    public string SignalText=>Signal is {} value?$"{value:0}%":"—";
}
public sealed record Choice(string Id, string Name);
public sealed class UiCommand : ICommand
{
    private readonly Action<object?> execute;
    private readonly Func<object?,bool> can;
    public UiCommand(Action execute,Func<bool>? can=null):this(_=>execute(),_=>can?.Invoke()??true){}
    public UiCommand(Action<object?> execute,Func<object?,bool> can){this.execute=execute;this.can=can;}
    public bool CanExecute(object? parameter) => can(parameter);
    public void Execute(object? parameter) => execute(parameter);
    public event EventHandler? CanExecuteChanged;
    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class RadioViewModel : INotifyPropertyChanged
{
    private readonly string root;
    public GameConnectionSettings ConnectionSettings {get;}
    private readonly Func<CatalogPackage, RadioSession>? sessionFactory;
    private readonly AudioFailureJournal failureJournal;
    private readonly DesktopSettingsStore? settingsStore;
    private readonly TelemetryEndpoint? liveEndpoint;
    private readonly Func<bool>? liveAvailable;
    private readonly Func<GameConnection?>? discover;
    private readonly GameDiscovery? gameDiscovery;
    private readonly IReadOnlyList<string>? liveArrays;
    private readonly bool diagnosticAccess;
    private readonly FavoriteStationsStore? favoriteStore;
    private HashSet<string> favoriteIds=new(StringComparer.Ordinal),eligibleIds=new(StringComparer.Ordinal);
    private CoverageResult? reception;
    private double? signalTarget;
    private string settingsNotice="";
    private bool showGamePanel=true;
    public string GamePanelNotice {get;private set;}="";
    private AudioFailure? shownFailure;
    private bool recoverableNotice;
    private readonly SemaphoreSlim operations = new(1, 1);
    private readonly List<UiCommand> commands = [];
    private bool suspended,audioAvailable=true,environmentResetting,releaseFailed;
    private long environmentVersion;
    private CatalogPackage? package;
    private RadioSession? session;
    private bool ready, busy, closing, replay;
    private string search = "", filter = "Все станции", arrayText = "cities_fr", error = "", source = "Нет источника координат", status = "Загрузка каталога…", playing = "Радио остановлено", geography = "География не выбрана · Auto недоступен";
    private double volume = 5;
    private int searchVersion, replayStep;
    private long appliedOrder = -1;
    private Choice profile;
    private AudioFormat format=AudioFormat.Auto;
    private StationRow? selected;
    private StationEntry? pendingStation;
    private IReadOnlyList<StationRow> visible = [];
    public RadioViewModel(string root, Func<CatalogPackage, RadioSession>? sessionFactory = null,DesktopSettingsStore? settingsStore=null,TelemetryEndpoint? liveEndpoint=null,Func<bool>? liveAvailable=null,IReadOnlyList<string>? liveArrays=null,bool diagnosticAccess=false,bool autoConnect=false,Func<GameConnection?>? discovery=null)
    {
        this.liveArrays=liveArrays;
        this.diagnosticAccess=diagnosticAccess;if(!diagnosticAccess)filter="Доступные станции";
        Filters=diagnosticAccess?["Все станции","Доступные по координатам","Избранное"]:["Доступные станции","Избранные"];
        this.liveEndpoint=liveEndpoint;this.liveAvailable=liveAvailable;
        if(autoConnect){gameDiscovery=discovery is null?new GameDiscovery(root):null;discover=discovery??gameDiscovery!.Poll;}
        this.root = root; this.sessionFactory = sessionFactory; profile = Profiles[0]; failureJournal = new(root);
        ConnectionSettings=new(root);ConnectionSettings.ConnectionChanged=()=>gameDiscovery?.Reset();
        this.settingsStore=settingsStore??(sessionFactory is null?new DesktopSettingsStore(RunDiagnostics.DirectoryPath is {} diagnostic
            ?Path.Combine(diagnostic,"settings")
            :Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TruckRadio")):null);
        HotkeyStore=this.settingsStore is null?null:new HotkeySettingsStore(Path.GetDirectoryName(this.settingsStore.FilePath)!);
        favoriteStore=this.settingsStore is null?null:new FavoriteStationsStore(Path.GetDirectoryName(this.settingsStore.FilePath)!);
        PlayCommand = Command(() => _ = Operate(async () => {
            await PrepareAudioStartAsync();
            if(session!.State.Mode==SelectionMode.Manual&&!CanSelect(pendingStation??Selected?.Entry??package?.Stations.FirstOrDefault(s=>s.Id==session.State.StationId)))return session.State;
            if(session!.State.Mode==SelectionMode.Manual)CheckManualFormat(pendingStation??Selected?.Entry??package?.Stations.FirstOrDefault(s=>s.Id==session.State.StationId));
            if (session!.State.Mode == SelectionMode.Manual && (pendingStation??Selected?.Entry) is { } row && session.State.StationId != row.Id)
                return await session.DispatchAsync(new SelectManual(row.Id));
            return await session.DispatchAsync(new Play());
        },audioWork:true), () => AudioCanStart && (session?.State.Mode == SelectionMode.Auto || CanSelect(pendingStation??Selected?.Entry??package?.Stations.FirstOrDefault(s=>s.Id==session?.State.StationId))),"Play");
        TuneCommand = Command(() => _ = Operate(async () => {if(!CanSelect(Selected?.Entry))return session!.State;await PrepareAudioStartAsync();CheckManualFormat(Selected!.Entry);return await session!.DispatchAsync(new SelectManual(Selected.Entry.Id));},persist:true,audioWork:true), () => AudioCanStart && CanSelect(Selected?.Entry));
        StopCommand = Command(() => _ = Operate(() => session!.DispatchAsync(new Stop())), () => Ready && !closing,"Stop");
        AutoCommand = Command(() => _ = Operate(() => session!.DispatchAsync(new SetAuto()),persist:true,audioWork:true), () => AudioCanStart && session?.Map.Cities.Count > 0);
        ManualCommand = Command(() => _ = Operate(() => session!.DispatchAsync(new SetManual()),persist:true), () => Ready && !Busy);
        FavoriteCommand = Command(()=>{if(Selected is {} row)ToggleFavorite(row);},()=>Ready&&!Busy&&Selected is not null);
        FavoriteRowCommand=new UiCommand(value=>{if(value is StationRow row&&Ready&&!Busy)ToggleFavorite(row);},value=>Ready&&!Busy&&value is StationRow);commands.Add(FavoriteRowCommand);
        ApplyMapCommand = Command(() => _ = Operate(async () => {
            var arrays = ArrayText.Split([',', ';', ' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(a => a.StartsWith("ets2:array:", StringComparison.Ordinal) ? a : "ets2:array:" + a).ToArray();
            var result = await session!.PrepareAsync(Profile.Id, arrays);
            ReplayRunning = false;
            Geography = arrays.Length == 0 ? "География не выбрана · Auto недоступен" : "География не проверена · " + string.Join(", ", arrays.Select(a => a.Replace("ets2:array:", "")));
            Source = "Нет источника координат";
            return result;
        }), () => diagnosticAccess && Ready && !Busy);
        ReplayCommand = Command(() => {
            if(liveEndpoint is not null||discover is not null)return;
            ReplayRunning = !ReplayRunning; replayStep = 0;
            if (!ReplayRunning) _ = Operate(() => session!.DispatchAsync(new SourceUnavailable(ConnectionState.Disconnected)));
        }, () => diagnosticAccess && AudioCanStart && liveEndpoint is null && discover is null && session?.Map.Cities.Count > 0);
        PreviousCommand=Command(()=>_ = StepStationAsync(-1),()=>AudioCanStart&&RegionStations().Length>0);
        NextCommand=Command(()=>_ = StepStationAsync(1),()=>AudioCanStart&&RegionStations().Length>0);
        PlayStopCommand=Command(()=>ExecuteIfAllowed(Current?.PlayRequested==true?StopCommand:PlayCommand),
            ()=>Current?.PlayRequested==true?StopCommand.CanExecute(null):PlayCommand.CanExecute(null));
        ModeToggleCommand=Command(()=>ExecuteIfAllowed(Current?.Mode==SelectionMode.Auto?ManualCommand:AutoCommand),
            ()=>Current?.Mode==SelectionMode.Auto?ManualCommand.CanExecute(null):AutoCommand.CanExecute(null));
        VolumeDownCommand=Command(()=>Volume-=5,()=>Ready&&!Busy&&!closing&&Volume>0);
        VolumeUpCommand=Command(()=>Volume+=5,()=>Ready&&!Busy&&!closing&&Volume<100);
    }
    private bool CanSelect(StationEntry? station)=>station is not null&&(diagnosticAccess||session?.Position is not null&&eligibleIds.Contains(station.Id));
    private void ToggleFavorite(StationRow row)=>_ = Operate(async()=>{
        var family=session!.Map.ExpandNetworkFavorites(new HashSet<string>{row.Entry.Id});
        if(favoriteIds.Overlaps(family))favoriteIds.ExceptWith(family);else favoriteIds.Add(row.Entry.Id);
        return await session!.RestoreFavoriteStationsAsync(favoriteIds);
    },persist:true);
    private void UpdateReception()
    {
        reception=session?.Position is {} position?CoverageCalculator.Evaluate(position,session.Map.Cities,session.Map.Regions,session.Map.Stations,currentStationId:Current?.PlayRequested==true?Current.StationId:null):null;
        eligibleIds=reception is null?new(StringComparer.Ordinal):StationReception.Eligible(reception);
        RefreshSignal();Changed(nameof(StationsNotice));
    }
    private void RefreshSignal()
    {
        var station=Current?.PlayRequested==true?package?.Stations.FirstOrDefault(s=>s.Id==Current.StationId):pendingStation??Selected?.Entry;
        var point=session?.Position;
        var candidate=station is null?null:session?.Map.Stations.FirstOrDefault(s=>s.Id==station.Id);
        var region=candidate is null?null:reception?.ForStation(candidate);
        if(region is null&&candidate is not null&&station is not null&&point is not null&&session is not null)
            region=CoverageCalculator.Evaluate(point,session.Map.Cities.Where(c=>c.RegionId==station.RegionId).ToArray(),
                session.Map.Regions.Select(r=>r.Id==station.RegionId?r with{AllowNearestFallback=true}:r).ToArray(),session.Map.Stations).ForStation(candidate!);
        signalTarget=point is null||region is null?null:StationReception.Percent(region.Q);
        Changed(nameof(SignalTarget));Changed(nameof(HasSignal));
    }
    public double? SignalTarget=>signalTarget;
    public bool HasSignal=>signalTarget is not null;
    public IReadOnlySet<string> FavoriteStationIds=>favoriteIds;
    public string StationsNotice=>session?.Position is null?"Ожидаем свежие координаты ETS2":eligibleIds.Count==0?"Нет принимаемых станций в текущем месте":Current?.Connection==ConnectionState.Paused?"Доступность по координатам · игра на паузе":"Доступны по текущему местоположению";
    private static void ExecuteIfAllowed(UiCommand command) {if(command.CanExecute(null))command.Execute(null);}
    public void ExecuteShortcut(ShortcutAction action) => ExecuteIfAllowed(action switch {
        ShortcutAction.PlayStop=>PlayStopCommand,ShortcutAction.Previous=>PreviousCommand,ShortcutAction.Next=>NextCommand,
        ShortcutAction.VolumeDown=>VolumeDownCommand,ShortcutAction.VolumeUp=>VolumeUpCommand,ShortcutAction.AutoManual=>ModeToggleCommand,
        _=>throw new ArgumentOutOfRangeException(nameof(action))
    });
    private StationEntry[] RegionStations()
    {
        string? region=session?.State is {Mode:SelectionMode.Manual,PlayRequested:false}&&(pendingStation??Selected?.Entry) is {} selected
            ?selected.RegionId:session?.State.RegionId??Selected?.Entry.RegionId;
        if(region is null&&session is {Live:true,State.Connection:ConnectionState.Driving,LastTelemetry.Frame:{} frame})
            region=CoverageCalculator.Evaluate(new(frame.X,frame.Z),session.Map.Cities,session.Map.Regions,session.Map.Stations).BestRegionId;
        var stations=package?.Stations.Where(s=>s.Playable&&s.RegionId==region&&(diagnosticAccess||CanSelect(s))).ToArray()??[];
        if(stations.Length==0&&!diagnosticAccess&&reception is not null)
            stations=package?.Stations.Where(s=>s.Playable&&s.RegionId==reception.BestRegionId&&CanSelect(s)).ToArray()??[];
        return stations;
    }
    private Task StepStationAsync(int direction)=>Operate(async()=> {
        var stations=RegionStations();if(stations.Length==0)return session!.State;
        string? id=session!.State.PlayRequested?session.State.StationId:pendingStation?.Id??Selected?.Entry.Id??session.State.StationId;
        int index=Array.FindIndex(stations,s=>s.Id==id);
        var target=stations[index<0?(direction>0?0:stations.Length-1):(index+direction+stations.Length)%stations.Length];
        bool requested=session.State.PlayRequested;
        Selected=new(target,session.Map.ExpandNetworkFavorites(favoriteIds).Contains(target.Id));
        if(!requested)return await session.DispatchAsync(new SetManual());
        await PrepareAudioStartAsync();CheckManualFormat(target);
        return await session.DispatchAsync(new SelectManual(target.Id));
    },persist:true,audioWork:true);
    private UiCommand Command(Action action, Func<bool> can,string? diagnosticName=null) {
        var c = new UiCommand(()=> {if(diagnosticName is not null)CommandInvoked?.Invoke(diagnosticName,can());action();}, can); commands.Add(c); return c;
    }
    internal event Action<string,bool>? CommandInvoked;
    internal event Action<AudioFailure>? FailureObserved;
    private bool AudioCanStart=>Ready&&!Busy&&!suspended&&audioAvailable&&!environmentResetting&&!releaseFailed;
    private async Task PrepareAudioStartAsync()
    {
        if(session?.LastFailure is {Stage:"output-write" or "mixer"}) {
            try {await session.ReleaseAudioAsync();shownFailure=null;}
            catch {releaseFailed=true;throw;}
        }
    }
    internal event Action<EnvironmentInterruption,bool,bool>? EnvironmentHandled;
    public UiCommand PlayCommand { get; }
    public UiCommand TuneCommand { get; }
    public UiCommand StopCommand { get; }
    public UiCommand AutoCommand { get; }
    public UiCommand ManualCommand { get; }
    public UiCommand FavoriteCommand { get; }
    public UiCommand FavoriteRowCommand { get; }
    public UiCommand ApplyMapCommand { get; }
    public UiCommand ReplayCommand { get; }
    public UiCommand PreviousCommand { get; }
    public UiCommand NextCommand { get; }
    public UiCommand PlayStopCommand { get; }
    public UiCommand ModeToggleCommand { get; }
    public UiCommand VolumeDownCommand { get; }
    public UiCommand VolumeUpCommand { get; }
    public HotkeySettingsStore? HotkeyStore { get; }
    public bool IsAutoMode=>Current?.Mode==SelectionMode.Auto;
    public bool IsManualMode=>!IsAutoMode;
    public string VolumePercent=>$"{Volume:0}%";
    public string PlaybackStatus=>Status.Contains(" · ",StringComparison.Ordinal)?Status[(Status.IndexOf(" · ",StringComparison.Ordinal)+3)..]:Status;
    public string PlayActionLabel=>Current?.PlayRequested==true?"Остановить":"Воспроизвести";
    public IReadOnlyList<Choice> Profiles { get; } = [new("ets2:profile:dlc", "Все DLC"), new("ets2:profile:quper-260", "Все DLC + Quper Mega Map Combo")];
    public IReadOnlyList<string> Filters {get;}
    public bool Ready { get => ready; private set { ready = value; Changed(); RefreshCommands(); } }
    public bool Busy { get => busy; private set { if(busy==value)return;busy = value; Changed(); RefreshCommands(); } }
    public bool ReplayRunning { get => replay; private set { replay = value; Changed(); } }
    public bool ShowGamePanel
    {
        get=>showGamePanel;
        set {
            if(!Ready||showGamePanel==value)return;
            showGamePanel=value;Changed();
            try {settingsStore?.SaveGamePanel(value);GamePanelNotice="";}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException) {
                GamePanelNotice="Не удалось сохранить настройку игровой панели. Она действует до закрытия плеера.";
            }
            Changed(nameof(GamePanelNotice));
        }
    }
    public string Search { get => search; set { search = value; Changed(); _ = FilterAsync(); } }
    public string Filter { get => filter; set { filter = value; Changed(); _ = FilterAsync(); } }
    public string ArrayText { get => arrayText; set { arrayText = value; Changed(); } }
    public Choice Profile { get => profile; set {
        if (profile == value) return; profile = value; Changed(); var profileId = value.Id;
        // A changed profile starts in Stop/Manual without an implicit geography selection.
        _ = Operate(async () => {
            ReplayRunning = false; Source = "Нет источника координат";
            await session!.PrepareAsync(profileId, []);
            Geography = session.Map.SilenceOutsideCoverage ? PreparedGeography : "География не выбрана · Auto недоступен";
            return await session.DispatchAsync(new SetManual());
        },persist:true);
    } }
    public AudioFormat Format { get => format; set { if (format == value) return; format = value; Changed(); _ = Operate(() => session!.SetFormatAsync(value)); } }
    public double Volume { get => volume; set { if(!double.IsFinite(value))return;volume = Math.Clamp(value, 0, 100); Changed(); Changed(nameof(VolumeLabel));Changed(nameof(VolumePercent)); _ = Operate(() => session!.DispatchAsync(new SetVolume(volume / 100)),persist:true); } }
    public string VolumeLabel => $"Громкость {Volume:0}%";
    public StationRow? Selected { get => selected; set { if(ReferenceEquals(selected,value))return;selected = value;if(value is not null)pendingStation=value.Entry; Changed();RefreshSignal(); RefreshPlayerLabels();RefreshCommands(); } }
    public string StationTitle=>Current?.PlayRequested==true?Playing:pendingStation?.Name??Selected?.Name??Playing;
    internal bool StationTitleIsName => Current?.PlayRequested==true
        ? package?.Stations.Any(s=>s.Id==Current.StationId)==true
        : pendingStation is not null || Selected is not null || package?.Stations.Any(s=>s.Id==Current?.StationId)==true;
    public string RegionLabel=>package?.Stations.FirstOrDefault(s=>s.Id==(Current?.PlayRequested==true?Current.StationId:pendingStation?.Id??Selected?.Entry.Id??Current?.StationId))?.RegionName??RegionStations().FirstOrDefault()?.RegionName??"Регион ещё не определён";
    public string PlaybackButtonLabel=>Current?.PlayRequested==true?"Stop":"Play";
    public string SourceSummary=>Current?.Connection switch {
        ConnectionState.Driving=>"Свежие координаты",ConnectionState.Paused=>"Игра на паузе",ConnectionState.Stale=>"Координаты устарели",
        ConnectionState.Incompatible=>"Источник несовместим",ConnectionState.Ambiguous=>"Источник неоднозначен",_=>discover is not null?"Ожидание ETS2":"Ожидание игры"
    };
    public string ReceptionLabel=>Current?.Q is {} q?$"Сигнал зоны: {(q*q<=.15?"чистый":q<1?"с помехами":"слабый")} · {SourceSummary}":SourceSummary;
    private void RefreshPlayerLabels() {foreach(var name in new[]{nameof(StationTitle),nameof(RegionLabel),nameof(PlaybackButtonLabel),nameof(ReceptionLabel),nameof(SourceSummary),nameof(IsAutoMode),nameof(IsManualMode),nameof(PlaybackStatus),nameof(PlayActionLabel)})Changed(name);}
    public IReadOnlyList<StationRow> Visible { get => visible; private set { visible = value; Changed(); Changed(nameof(CountLabel)); } }
    public string CountLabel => $"{Visible.Count} станций";
    public string Error { get => error; private set { error = value; Changed(); } }
    private string connectionNotice="";
    public string ConnectionNotice {get=>connectionNotice;private set {connectionNotice=value;Changed();}}
    public string Source { get => source; private set { source = value; Changed(); } }
    public string Status { get => status; private set { status = value; Changed(); } }
    public string Playing { get => playing; private set { playing = value; Changed(); } }
    public string Geography { get => geography; private set { geography = value; Changed(); } }
    public double LastSearchMilliseconds { get; private set; }
    public int SearchGeneration => searchVersion;
    public int CompletedSearchGeneration { get; private set; }
    public double LastCommandMilliseconds { get; private set; }
    public CoordinatorSnapshot? Current => session?.State;
    internal int? GameProcessId => session?.GameProcessId;
    public string? ErrorLogPath => failureJournal.FilePath;
    public string SettingsStatus=>settingsNotice;
    private void CheckManualFormat(StationEntry? station)
    {
        if(station?.Address is {} address&&Format is AudioFormat.Mp3 or AudioFormat.Aac&&new Uri(address).AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase)) {
            var error=new InvalidOperationException("HLS address requires an HLS demux selection");
            throw new AudioOperationException(AudioFailure.Capture(0,"format-selection",error,"HLS_MODE_REQUIRED"),error);
        }
    }
    private const string PreparedGeography = "Mega Map 0.2 · расчётное покрытие";
    internal RadioMap? LoadedMap => session?.Map;

    public async Task InitializeAsync()
    {
        try {
            var loaded = await Task.Run(() => CatalogPackage.Load(Path.Combine(root, "data/catalogs/ets2")));
            if(liveArrays is null&&(liveEndpoint is not null||discover is not null)) {
                loaded=CatalogPackage.AttachPreparedMapIfPresent(root,loaded);
                if(!loaded.HasPreparedMap) {
                    if(!Directory.Exists(Path.Combine(root,CountryCatalogs.RelativePath)))
                        loaded=loaded.WithTransmit(TransmitRadioAddition.Load(Path.Combine(root,TransmitRadioAddition.RelativePath),loaded));
                    loaded=CountryCatalogs.AttachIfPresent(root,loaded);
                }
            }
            if (closing) return;
            package = loaded;
            session = sessionFactory?.Invoke(loaded) ?? new RadioSession(loaded, resolve => {
                if (RunDiagnostics.AudioBlocked) {
                    RunDiagnostics.Record("audio-factory-requested");
                    var blocked = new InvalidOperationException("Audio is disabled during startup diagnostics");
                    throw new AudioOperationException(AudioFailure.Capture(0,"startup-diagnostic",blocked),blocked);
                }
                WaveOutPcmOutput output;
                try {output = new WaveOutPcmOutput();}
                catch(Exception error) {throw new AudioOperationException(AudioFailure.Capture(0,"output-open",error),error);}
                var packaged = File.Exists(Path.Combine(root,"audio/audio-min-manifest.json"));
                try { return new MixedAudioPlayer(Path.Combine(root, packaged?"audio/vlc":"lab/stage1/.tools/vlc-audio-min-v2"), Path.Combine(root, packaged?"audio/audio-min-manifest.json":"lab/stage1/evidence/audio-min-manifest.json"), resolve, output, OriginalRadioNoise.Load(Path.Combine(root,"data/audio/local-radio"))); }
                catch(Exception error) {
                    try {output.Dispose();} catch(Exception cleanup) {failureJournal.Record(AudioFailure.Capture(0,"output-close",cleanup));}
                    throw new AudioOperationException(AudioFailure.Capture(0,"decoder-init",error),error);
                }
            },VerifiedStreamFormats.Load(root,loaded),liveEndpoint,liveAvailable,discover:discover);
            IReadOnlyCollection<string> savedRegionalFavorites = [];
            if(settingsStore is {} store) {
                var (restored,panelVisible)=await Task.Run(()=>(store.Load(),store.LoadGamePanel()));
                showGamePanel=panelVisible;Changed(nameof(ShowGamePanel));
                volume=restored.Value.Volume*100;Changed(nameof(Volume));Changed(nameof(VolumeLabel));Changed(nameof(VolumePercent));
                savedRegionalFavorites=restored.Value.Favorites.Values;
                var favorites=restored.Value.Favorites.Where(f=>session.Map.Stations.Any(s=>s.Id==f.Value&&s.RegionId==f.Key&&s.Playable)).ToDictionary();
                await session.RestoreFavoritesAsync(favorites);
                await session.DispatchAsync(restored.Value.Mode==SelectionMode.Auto?new SetAuto():new SetManual());
                settingsNotice=restored.Notice;
                if(favorites.Count!=restored.Value.Favorites.Count)settingsNotice="Недоступные записи избранного пропущены; остальные настройки восстановлены.";
                Changed(nameof(SettingsStatus));
            }
            var restoredFavorites=favoriteStore?.Load(savedRegionalFavorites)??(new HashSet<string>(savedRegionalFavorites,StringComparer.Ordinal),"");
            favoriteIds=restoredFavorites.Item1.Where(id=>loaded.Stations.Any(s=>s.Id==id)).ToHashSet(StringComparer.Ordinal);
            if(restoredFavorites.Item2.Length>0){settingsNotice=restoredFavorites.Item2;Changed(nameof(SettingsStatus));}
            await session.RestoreFavoriteStationsAsync(favoriteIds);
            if(loaded.HasPreparedMap) {
                profile=Profiles[1];Changed(nameof(Profile));
                Geography=PreparedGeography;
            } else if(liveEndpoint is not null||discover is not null) {
                profile=Profiles[1];Changed(nameof(Profile));
                try {
                    var arrays = liveArrays ?? GeographyPreset.Load(Path.Combine(root,GeographyPreset.RelativePath),loaded).ArrayIds;
                    var correction=liveArrays is null?JapanGeographyCorrection.Load(Path.Combine(root,JapanGeographyCorrection.RelativePath),loaded):null;
                    var addition=liveArrays is null&&!loaded.HasCountries?KazakhstanGeographyAddition.Load(Path.Combine(root,KazakhstanGeographyAddition.RelativePath),loaded):null;
                    var russia=liveArrays is null&&!loaded.HasCountries?RussiaCoordinatesCorrection.Load(Path.Combine(root,RussiaCoordinatesCorrection.RelativePath),loaded):null;
                    var centralAsia=liveArrays is null&&!loaded.HasCountries?CentralAsiaGeographyCorrection.Load(Path.Combine(root,CentralAsiaGeographyCorrection.RelativePath),loaded):null;
                    var kyrgyzstan=liveArrays is null&&!loaded.HasCountries?KyrgyzstanGeographyAddition.Load(Path.Combine(root,KyrgyzstanGeographyAddition.RelativePath),loaded):null;
                    arrayText=string.Join(",",arrays.Select(a=>a.Replace("ets2:array:","")));Changed(nameof(ArrayText));
                    await session.PrepareAsync(profile.Id,arrays.Select(a=>a.StartsWith("ets2:array:",StringComparison.Ordinal)?a:"ets2:array:"+a).ToArray(),correction,addition,kyrgyzstan,centralAsia,russia);
                    Geography=liveArrays is null ? GeographyPreset.DisplayName+$" · 53 массива / {session.Map.Cities.Count} точек" : "Пилот ETS2 · диагностическая география · "+arrayText+" · приблизительно";
                    if(correction is not null)Geography+=correction.Enabled?" · Япония: перенос по контрольным точкам, удалённые города не проверены":" · поправка Японии отключена";
                } catch(InvalidDataException error) when(liveArrays is null) {
                    arrayText="";Changed(nameof(ArrayText));
                    Geography=error.Message;
                    await session.PrepareAsync(profile.Id,[]);
                }
                await session.DispatchAsync(new SetManual());
            }
            Ready = true; Apply(await session.DispatchAsync(new SetVolume(volume / 100))); await FilterAsync(false);
            if (session.Map.SilenceOutsideCoverage)
                RunDiagnostics.Record("coverage-profile-ready");
        } catch (Exception error) { ShowFailure(AudioFailure.Capture(0,"catalog-load",error)); Status = "Запуск остановлен"; }
    }
    private async Task Operate(Func<Task<CoordinatorSnapshot>> work, bool refreshList = true,bool persist=false,bool audioWork=false,bool background=false)
    {
        if (!Ready || closing) return;
        var version=environmentVersion;
        await operations.WaitAsync();
        try {
            if (closing) return;
            if(audioWork&&(version!=environmentVersion||suspended||!audioAvailable||environmentResetting||releaseFailed))return;
            if(!background)Busy = true; if (refreshList) Error = "";
            var watch = Stopwatch.StartNew(); var result = await work(); LastCommandMilliseconds = watch.Elapsed.TotalMilliseconds;
            Apply(result);
            if(persist)await SaveSettingsAsync();
            if(session?.LastFailure is {} fault&&!ReferenceEquals(fault,shownFailure)) {
                ShowFailure(fault);
                if(result is {Mode:SelectionMode.Auto,PlayRequested:true}&&fault.Stage is "output-open" or "output-write" or "mixer" or "decoder-init")
                    Apply(await session.DispatchAsync(new Stop()));
            }
            if (refreshList || !diagnosticAccess || Filter == "Доступные по координатам") await FilterAsync(false);
        } catch (Exception error) {
            ReplayRunning = false;
            var known=session?.LastFailure;
            ShowFailure(error is AudioOperationException operation ? operation.Failure
                :known is {Stage:"output-open" or "output-write" or "mixer" or "decoder-init"}?known
                :AudioFailure.Capture(session?.State.Generation??0,"ui-command",error));
            if (session is not null) { try { Apply(await session.DispatchAsync(new Stop())); } catch { Status = "Ошибка аудио · закройте окно"; } }
        } finally { if(!background)Busy = false; operations.Release(); }
    }
    private void ShowFailure(AudioFailure failure)
    {
        shownFailure=failure;
        FailureObserved?.Invoke(failure);
        var log=failureJournal.Record(failure);
        bool stationFailure=failure.Stage is "transport" or "format-detection"||failure is {Stage:"decoder",Code:"DECODER_NO_PCM"};
        if(session?.State is {Mode:SelectionMode.Auto,PlayRequested:true} state&&stationFailure) {
            recoverableNotice=true;Error="";
            ConnectionNotice=state.Playback is PlaybackState.Playing or PlaybackState.WaitingForStations?"":"Поток сейчас недоступен · Auto продолжает подбор";
        } else {
            recoverableNotice=false;ConnectionNotice="";
            Error=$"{AudioFailureJournal.Describe(failure)}. Код: {failure.Code}. {log}";
        }
        Changed(nameof(ErrorLogPath));
    }
    private void Apply(CoordinatorSnapshot state)
    {
        if (state.EventOrder < appliedOrder || closing) return; appliedOrder = state.EventOrder;
        if(recoverableNotice&&(!state.PlayRequested||state.Mode!=SelectionMode.Auto||state.Playback is PlaybackState.Playing or PlaybackState.WaitingForStations)) {
            ConnectionNotice="";Error="";
            if(!state.PlayRequested||state.Mode!=SelectionMode.Auto||state.Playback==PlaybackState.Playing)recoverableNotice=false;
        }
        var playback = state.Playback switch {
            PlaybackState.Stopped => "Остановлено", PlaybackState.Buffering => "Подключение / переход", PlaybackState.Playing => "Воспроизведение",
            PlaybackState.RetryWaiting => "Ожидание повторной попытки", PlaybackState.AddressQuarantined => "Адрес временно недоступен",
            PlaybackState.AllStreamsFailed => "Станции недоступны · нажмите Play для повтора", _ => "Нет доступной станции" };
        if(state.Playback==PlaybackState.WaitingForStations)playback=state.Connection!=ConnectionState.Driving
            ?"Станции сейчас недоступны · ожидаем свежие координаты или новую зону"
            :$"Станции сейчас недоступны · повтор через {Math.Ceiling((state.RetryInMilliseconds??0)/1000.0):0} с или новая зона";
        Status = (state.Mode == SelectionMode.Auto ? "Auto" : "Manual") + " · " + playback;
        Playing = package?.Stations.FirstOrDefault(s => s.Id == state.StationId)?.Name ?? "Радио остановлено";
        Source = state.Connection switch {
            ConnectionState.Driving => "Синтетический маршрут · координаты достоверны для лаборатории",
            ConnectionState.Paused => "Синтетический маршрут · пауза", ConnectionState.WaitingForDriving => "Лаборатория · ожидание синтетических координат",
            ConnectionState.Stale => "Источник устарел · Auto ожидает координаты", ConnectionState.Ambiguous => "Неоднозначный источник",
            ConnectionState.Incompatible => "Несовместимый источник", _ => "Нет источника координат" };
        if(session?.Live==true) {
            var label=state.Connection switch {
                ConnectionState.Driving=>"Движение · свежие координаты",
                ConnectionState.Paused=>"Пауза",ConnectionState.Stale=>"Кадры устарели · Auto ожидает",
                ConnectionState.Incompatible=>"Несовместимый формат телеметрии · проверьте версию модуля",ConnectionState.Ambiguous=>"Неоднозначный источник",
                ConnectionState.Disconnected=>"Нет связи с игрой",_=>"Ожидание свежих кадров движения"
            };
            Source="ETS2 · "+label;
            if(session.LastTelemetry?.Frame is {} telemetryFrame && Version.TryParse(telemetryFrame.GameVersion,out var gameVersion))
                Source+=" · "+GameCompatibility.Describe(gameVersion);
            if(discover is not null&&state.Connection==ConnectionState.Disconnected)Source=gameDiscovery?.Status??"Ожидание ETS2";
            if(state.Connection==ConnectionState.Driving&&session.LastTelemetry?.Frame is {} frame) {
                var nearest=session.Map.Cities.MinBy(c=>Math.Pow(c.X-frame.X,2)+Math.Pow(c.Z-frame.Z,2));
                Source+=$" · X {frame.X:0.0}, Z {frame.Z:0.0}";
                if(nearest is not null)Source+=$" · ближайшая зона: {nearest.GameName}";
                if(state.Q is {} q)Source+=$" · q {q:0.000}";
            }
        }
        Changed(nameof(Current));UpdateReception();RefreshPlayerLabels(); RefreshCommands();
    }
    public async Task TickAsync()
    {
        if (!Ready || Busy || closing || suspended||environmentResetting||releaseFailed||operations.CurrentCount == 0) return;
        await Operate(async () => {
            if(session!.Live)return await session.PollTelemetryAsync();
            if (ReplayRunning && session.Map.Cities.Count > 0) {
                var cities = session.Map.Cities; var city = cities[(replayStep / 32) % cities.Count];
                bool outside = replayStep % 32 >= 24; replayStep++;
                var position = outside ? new WorldPosition(cities.Max(c => c.X) + 1_000_000, cities.Max(c => c.Z) + 1_000_000) : new(city.X, city.Z);
                return await session.ReplayAsync(position);
            }
            return await session!.DispatchAsync(new Tick());
        }, false,background:true);
    }
    public async Task HandleEnvironmentAsync(EnvironmentInterruption kind,bool endpointAvailable=true)
    {
        if(closing)return;
        var version=++environmentVersion;
        if(kind==EnvironmentInterruption.Suspend)suspended=true;
        if(kind==EnvironmentInterruption.Resume)suspended=false;
        if(kind==EnvironmentInterruption.AudioChanged)audioAvailable=endpointAvailable;
        environmentResetting=true;ReplayRunning=false;RefreshCommands();
        if(!Ready||session is null) {environmentResetting=false;return;}
        await Operate(async ()=> {
            try {var state=await session.ReleaseAudioAsync();releaseFailed=false;shownFailure=null;return state;}
            catch {releaseFailed=true;throw;}
        },false);
        if(version!=environmentVersion||closing)return;
        environmentResetting=false;
        Error=releaseFailed?"Не удалось освободить аудиоустройство. Закройте окно перед повторным запуском.":kind switch {
            EnvironmentInterruption.Suspend=>"Воспроизведение остановлено перед сном.",
            EnvironmentInterruption.Resume=>"Компьютер проснулся. Для продолжения нажмите Play.",
            _=>endpointAvailable?"Устройство звука изменилось. Нажмите Play для продолжения на текущем устройстве Windows."
                :"Устройство вывода звука недоступно. Подключите или выберите устройство в Windows."
        };
        RefreshCommands();
        EnvironmentHandled?.Invoke(kind,endpointAvailable,!releaseFailed);
    }
    public async Task FilterAsync(bool debounce = true)
    {
        if (package is null || session is null || closing) return;
        int version = ++searchVersion; var watch = Stopwatch.StartNew();
        var mapIds=session.Map.Stations.Select(s=>s.Id).ToHashSet(StringComparer.Ordinal);
        var query = Search.Trim(); var kind = Filter; var entries = package.Stations.Where(s=>mapIds.Contains(s.Id)).ToArray();
        var playingId=Current is {PlayRequested:true,Playback:PlaybackState.Playing}?Current.StationId:null;
        var favorites = session.Map.ExpandNetworkFavorites(favoriteIds);
        HashSet<string>? available = !diagnosticAccess||kind=="Доступные по координатам"?new(eligibleIds,StringComparer.Ordinal):null;
        if(available is not null && playingId is not null && !available.Contains(playingId) &&
            session.Map.Stations.FirstOrDefault(s=>s.Id==playingId)?.Network is {} network &&
            session.Map.Stations.Any(s=>s.Network==network&&available.Contains(s.Id)))playingId=null;
        var signals=reception is null?new Dictionary<string,double>():session.Map.Stations
            .Where(s=>reception.ForStation(s) is not null).ToDictionary(s=>s.Id,s=>StationReception.Percent(reception.ForStation(s)!.Q));
        if(playingId is not null&&entries.FirstOrDefault(s=>s.Id==playingId) is {} playing&&SignalTarget is {} currentSignal)
            signals.TryAdd(playing.Id,currentSignal);
        if (debounce) await Task.Delay(100);
        if (version != searchVersion || closing) return;
        var result = await Task.Run(() => entries.Where(s => s.Playable && (s.Id==playingId||
            (kind is not ("Избранное" or "Избранные") || favorites.Contains(s.Id)) &&
            (available is null || available.Contains(s.Id)) && (s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || s.RegionName.Contains(query, StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(s=>s.Id==playingId).ThenByDescending(s=>signals.GetValueOrDefault(s.Id,-1))
            .ThenBy(s=>s.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(s=>s.Id,StringComparer.Ordinal)
            .Select(s => new StationRow(s, favorites.Contains(s.Id),signals.TryGetValue(s.Id,out var strength)?strength:null,s.Id==playingId)).ToArray());
        if (version != searchVersion || closing) return;
        if(!diagnosticAccess&&session.Position is null)result=result.Where(s=>s.IsPlaying).ToArray();
        var selectedId = Selected?.Entry.Id;
        var existing=Visible.ToDictionary(s=>s.Entry.Id,StringComparer.Ordinal);
        var stable=result.Select(row=>{
            if(!existing.TryGetValue(row.Entry.Id,out var previous))return row;
            previous.Update(row.Favorite,row.Signal,row.IsPlaying);return previous;
        }).ToArray();
        if(!Visible.SequenceEqual(stable)){Visible=stable;Selected=stable.FirstOrDefault(s=>s.Entry.Id==selectedId);}
        LastSearchMilliseconds = watch.Elapsed.TotalMilliseconds;
        CompletedSearchGeneration = version;
    }
    public async Task CloseAsync()
    {
        if (closing) return; closing = true; ReplayRunning = false; ++searchVersion; Ready = false;
        await operations.WaitAsync();
        try { if (session is not null) {try {await SaveSettingsAsync();}finally {await session.DisposeAsync();}} }
        finally { operations.Release(); }
    }
    private async Task SaveSettingsAsync()
    {
        if(settingsStore is null||session is null)return;
        var value=new DesktopSettings(1,volume/100,session.State.Mode,new(session.Map.Favorites));
        try {
            if(favoriteStore is not null)await Task.Run(()=>favoriteStore.Save(favoriteIds));
            await Task.Run(()=>settingsStore.Save(value));
            if(settingsNotice.Length>0) {settingsNotice="";Changed(nameof(SettingsStatus));}
        }
        catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException) {
            settingsNotice="Не удалось сохранить настройки. Предыдущая сохранённая версия остаётся доступной.";
            Changed(nameof(SettingsStatus));
        }
    }
    private void RefreshCommands() { foreach (var c in commands) c.Refresh(); }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
