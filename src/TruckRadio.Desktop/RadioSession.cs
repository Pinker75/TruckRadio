using System.Diagnostics;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Data;
using TruckRadio.Domain;
using TruckRadio.Telemetry;

namespace TruckRadio.Desktop;

/// <summary>All lifecycle calls execute off the dispatcher, in one bounded serialized lane.</summary>
public sealed class RadioSession : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Func<long> elapsed;
    private readonly CatalogPackage package;
    private readonly AudioCoordinatorHost host;
    private readonly LazyPlayer player;
    private long sequence;
    private bool disposed;
    private int waiting;
    private MappedTelemetrySource? liveSource;
    private readonly Func<GameConnection?>? discover;
    private readonly TelemetryEndpoint? pinnedEndpoint;
    private GameConnection? connection;
    private readonly Func<bool>? sourceAvailable;
    private WorldPosition? lastPosition;
    private long positionAt,lastPositionSequence;
    private string? positionSession;
    private HashSet<string>? favoriteStationIds;
    private bool preferredChanged;
    public WorldPosition? Position=>State.Connection is ConnectionState.Driving or ConnectionState.Paused&&elapsed()-positionAt<=3000?lastPosition:null;
    public TelemetryReadResult? LastTelemetry {get;private set;}
    public bool Live => liveSource is not null||discover is not null;
    internal int? GameProcessId => (discover is null ? pinnedEndpoint : connection?.Endpoint) is { Laboratory: false } endpoint
        ? endpoint.WriterPid : null;
    public RadioMap Map { get; private set; }
    public AudioFormat Format { get; private set; } = AudioFormat.Auto;
    public CoordinatorSnapshot State => host.State;
    public AudioFailure? LastFailure => player.LastFailure;
    public RadioSession(CatalogPackage package, Func<Func<string, AudioSource?>, IAudioPlayer> factory,IReadOnlyDictionary<string,AudioFormat>? verifiedFormats=null,TelemetryEndpoint? endpoint=null,Func<bool>? sourceAvailable=null,Func<long>? milliseconds=null,Func<GameConnection?>? discover=null,Func<int,int>? chooseStation=null)
    {
        elapsed=milliseconds??(()=>clock.ElapsedMilliseconds);
        if(endpoint is not null&&discover is not null)throw new ArgumentException("Choose pinned or discovered telemetry");
        this.discover=discover;
        pinnedEndpoint=endpoint;
        if(endpoint is not null)liveSource=new(endpoint);
        this.sourceAvailable=sourceAvailable;
        this.package = package; Map = package.CreateMap(package.HasPreparedMap||package.HasTransmit?"ets2:profile:quper-260":"ets2:profile:dlc", []);
        var rows = package.Stations.ToDictionary(s => s.Id);
        player = new LazyPlayer(() => factory(id => rows.TryGetValue(id, out var row) && row.Address is not null
            ? new(new Uri(row.Address), Format,verifiedFormats is not null&&verifiedFormats.TryGetValue(id,out var known)?known:null) : null));
        host = new(new RadioCoordinator(Map,chooseStation), player);
    }
    private async Task<CoordinatorSnapshot> Run(Func<Task<CoordinatorSnapshot>> work)
    {
        if (Interlocked.Increment(ref waiting) > 64) { Interlocked.Decrement(ref waiting); throw new InvalidOperationException("Command queue full"); }
        try {
            await gate.WaitAsync().ConfigureAwait(false);
            try { ObjectDisposedException.ThrowIf(disposed, this); return await Task.Run(work).ConfigureAwait(false); }
            finally { gate.Release(); }
        } finally { Interlocked.Decrement(ref waiting); }
    }
    private Task<CoordinatorSnapshot> Send(RadioEvent input) => host.DispatchAsync(elapsed(), input);
    public Task<CoordinatorSnapshot> DispatchAsync(RadioEvent input) => Run(() => {
        if(Live&&input is Frames)throw new InvalidOperationException("Replay cannot replace a live source");
        return Send(input);
    });
    public Task<CoordinatorSnapshot> PollTelemetryAsync()=>Run(async()=> {
        if(discover is not null) {
            var next=discover();
            if(next is not null&&!next.Available())next=null;
            if(next?.Endpoint!=connection?.Endpoint) {
                await Send(new Stop());await host.FlushAsync();await player.ReleaseAsync();
                await Send(new SelectSource(null));
                lastPosition=null;positionSession=null;lastPositionSequence=0;LastTelemetry=null;
                connection=next;liveSource=next is null?null:new(next.Endpoint);
            }
            if(liveSource is null){LastTelemetry=new(TelemetryReadStatus.Missing);return await Send(new SourceUnavailable(ConnectionState.Disconnected));}
        }
        if(liveSource is null)throw new InvalidOperationException("No live endpoint configured");
        if(sourceAvailable is not null&&!sourceAvailable()) {
            LastTelemetry=new(TelemetryReadStatus.Stopped);
            await Send(new SourceUnavailable(ConnectionState.Disconnected));
        } else {
            var poll=liveSource.Poll(Random.Shared.NextDouble());LastTelemetry=poll.ReadResult;
            if(poll.ReadResult.Frame is {} frame){ObservePosition(frame);await ApplyPreferredAsync(lastPosition);}
            await Send(poll.Event);
        }
        return await Send(new Tick());
    });
    public Task<CoordinatorSnapshot> ReleaseAudioAsync()=>Run(async ()=> {
        await Send(new Stop());
        var state=await Send(new SourceUnavailable(ConnectionState.Disconnected));
        try {await host.FlushAsync();}
        finally {await player.ReleaseAsync();}
        return state;
    });
    public Task<CoordinatorSnapshot> RestoreFavoritesAsync(IReadOnlyDictionary<string,string> favorites)=>Run(async ()=> {
        var next=new Dictionary<string,string>(favorites);
        var result=await Send(new SetFavorites(next));
        Map=Map.WithFavorites(next);return result;
    });
    public Task<CoordinatorSnapshot> RestoreFavoriteStationsAsync(IEnumerable<string> ids)=>Run(async()=> {
        var known=package.Stations.Select(s=>s.Id).ToHashSet(StringComparer.Ordinal);
        favoriteStationIds=ids.Where(known.Contains).ToHashSet(StringComparer.Ordinal);
        preferredChanged=true;
        await ApplyPreferredAsync(Position);return State;
    });
    private void ObservePosition(TelemetryFrame frame)
    {
        if(frame.Active&&frame.PositionValid&&double.IsFinite(frame.X)&&double.IsFinite(frame.Z)&&
            (frame.SessionId!=positionSession||frame.Sequence>lastPositionSequence)) {
            lastPosition=new(frame.X,frame.Z);positionAt=elapsed();lastPositionSequence=frame.Sequence;positionSession=frame.SessionId;
        }
    }
    private async Task ApplyPreferredAsync(WorldPosition? position)
    {
        if(favoriteStationIds is null)return;
        var eligible=position is null?null:StationReception.Eligible(CoverageCalculator.Evaluate(position,Map.Cities,Map.Regions,Map.Stations,currentStationId:State.PlayRequested?State.StationId:null));
        var networkFavorites=Map.ExpandNetworkFavorites(favoriteStationIds);
        var currentFavoriteIds=Map.Stations.Where(s=>s.Playable&&networkFavorites.Contains(s.Id)).Select(s=>s.Id).ToHashSet(StringComparer.Ordinal);
        var next=package.Stations.Where(s=>currentFavoriteIds.Contains(s.Id)).GroupBy(s=>s.RegionId)
            .ToDictionary(g=>g.Key,g=>(g.FirstOrDefault(s=>eligible?.Contains(s.Id)==true)??g.First()).Id);
        if(!preferredChanged&&next.Count==Map.Favorites.Count&&next.All(p=>Map.Favorites.TryGetValue(p.Key,out var id)&&id==p.Value))return;
        await Send(new SetFavorites(next,currentFavoriteIds));preferredChanged=false;Map=Map.WithFavorites(next);
    }
    public Task<CoordinatorSnapshot> PrepareAsync(string profile, IReadOnlyList<string> arrays,JapanGeographyCorrection? correction=null,KazakhstanGeographyAddition? addition=null,KyrgyzstanGeographyAddition? kyrgyzstan=null,CentralAsiaGeographyCorrection? centralAsia=null,RussiaCoordinatesCorrection? russia=null) => Run(async () => {
        var next = package.CreateMap(profile, arrays, Map.Favorites);
        if(correction is not null)next=correction.Apply(next,package);
        if(addition is not null)next=addition.Apply(next);
        if(kyrgyzstan is not null)next=kyrgyzstan.Apply(next);
        if(centralAsia is not null)next=centralAsia.Apply(next);
        if(russia is not null)next=russia.Apply(next);
        await Send(new Stop()); Map = next;lastPosition=null;await Send(new ChangeMap(next));preferredChanged=true;await ApplyPreferredAsync(null);return State;
    });
    public Task<CoordinatorSnapshot> SetFormatAsync(AudioFormat format) => Run(async () => {
        if (!Enum.IsDefined(format)) throw new ArgumentException("Invalid format");
        var result = await Send(new Stop()); await host.FlushAsync(); Format = format; return result;
    });
    public Task<CoordinatorSnapshot> FavoriteAsync(StationEntry station) => Run(async () => {
        var next = new Dictionary<string, string>(Map.Favorites);
        if (next.TryGetValue(station.RegionId, out var id) && id == station.Id) next.Remove(station.RegionId);
        else next[station.RegionId] = station.Id;
        var result = await Send(new SetFavorites(next));
        Map = Map.WithFavorites(next); return result;
    });
    public Task<CoordinatorSnapshot> ReplayAsync(WorldPosition position, bool paused = false) => Run(() => {
        if(Live)throw new InvalidOperationException("Replay cannot replace a live source");
        return ReplayPosition();
        async Task<CoordinatorSnapshot> ReplayPosition(){var frame=new TelemetryFrame("ets2","1.61",1,"synthetic-replay","desktop-lab",++sequence,sequence,true,paused,true,position.X,position.Z);ObservePosition(frame);await ApplyPreferredAsync(lastPosition);return await Send(new Frames([frame]));}
    });
    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try {
            if (disposed) return; disposed = true;
            await Task.Run(async () => { try { await Send(new Stop()); } finally { await host.DisposeAsync(); } }).ConfigureAwait(false);
        } finally { gate.Release(); }
    }
    private sealed class LazyPlayer(Func<IAudioPlayer> factory) : IBatchedAudioPlayer, IAudioDiagnosticSource
    {
        private IAudioPlayer? player;
        public AudioFailure? LastFailure => (player as IAudioDiagnosticSource)?.LastFailure;
        public Task ApplyAsync(AudioAction action) => ApplyBatchAsync([action]);
        public Task ApplyBatchAsync(IReadOnlyList<AudioAction> actions) {
            if (player is null && actions.Any(a => a.Kind == AudioActionKind.Play)) player = factory();
            if (player is IBatchedAudioPlayer batched) return batched.ApplyBatchAsync(actions);
            return ApplySequential(actions);
        }
        private async Task ApplySequential(IReadOnlyList<AudioAction> actions) { if (player is not null) foreach (var a in actions) await player.ApplyAsync(a); }
        public Task FlushAsync() => player?.FlushAsync() ?? Task.CompletedTask;
        public IReadOnlyList<AudioFeedback> DrainFeedback() => player?.DrainFeedback() ?? [];
        public AudioStatus Status => player?.Status ?? new(0, null, 0, 0, 0, 0, false);
        public PcmSnapshot? Capture => player?.Capture;
        public async Task ReleaseAsync() {
            if(player is null)return;
            await player.DisposeAsync();player=null;
        }
        public ValueTask DisposeAsync() => player?.DisposeAsync() ?? ValueTask.CompletedTask;
    }
}
