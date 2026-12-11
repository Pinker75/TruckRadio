using TruckRadio.Domain;

namespace TruckRadio.Application;

public enum SelectionMode { Manual, Auto }
public enum PlaybackState { Stopped, Buffering, Playing, RetryWaiting, AllStreamsFailed, AddressQuarantined, NoStation, WaitingForStations }
public enum AudioActionKind { Play, Stop, Cancel, Reception, Volume }
public enum AudioFeedbackKind { Playing, Failed, Volume }

public sealed record AudioAction(long Order, long AtMilliseconds, long Generation, AudioActionKind Kind,
    string? StationId, string? RegionId, double? Q, ReceptionLevels? Levels, double MasterVolume = 1);
public sealed record CoordinatorSnapshot(long EventOrder, ConnectionState Connection, SelectionMode Mode,
    bool PlayRequested, PlaybackState Playback, string? StationId, string? RegionId,
    long Generation, string Reason, double? Q, long? RetryInMilliseconds = null);

public abstract record RadioEvent;
public sealed record Frames(IReadOnlyList<TelemetryFrame> Items, double RandomSample = 0.5) : RadioEvent;
public sealed record Tick : RadioEvent;
public sealed record SetAuto : RadioEvent;
public sealed record SetManual : RadioEvent;
public sealed record SelectManual(string StationId) : RadioEvent;
public sealed record Play : RadioEvent;
public sealed record Stop : RadioEvent;
public sealed record SelectSource(string? SourceId) : RadioEvent;
public sealed record SourceUnavailable(ConnectionState State) : RadioEvent;
public sealed record ChangeMap(RadioMap Map) : RadioEvent;
public sealed record SetVolume(double Value) : RadioEvent;
public sealed record SetFavorites(IReadOnlyDictionary<string, string> Values,IReadOnlySet<string>? StationIds=null) : RadioEvent;
public sealed record AudioFeedback(long Generation, AudioFeedbackKind Kind, double? ActualVolume = null) : RadioEvent;

/// <summary>Explicit prepared geography; synthetic fixtures are permitted. Not a package verifier.</summary>
public sealed class RadioMap
{
    public string ProfileId { get; }
    public IReadOnlyList<CoverageCity> Cities { get; }
    public IReadOnlyList<CoverageRegion> Regions { get; }
    public IReadOnlyList<RadioCandidate> Stations { get; }
    public IReadOnlyDictionary<string, string> Favorites { get; }
    public bool SilenceOutsideCoverage { get; }
    // Opaque canonical address keys, not URLs. Aliases of one stream must share one key.
    public IReadOnlyDictionary<string, string> StreamKeys { get; }

    public RadioMap(string profileId, IEnumerable<CoverageCity> cities, IEnumerable<CoverageRegion> regions,
        IEnumerable<RadioCandidate> stations, IReadOnlyDictionary<string, string>? streamKeys = null,
        IReadOnlyDictionary<string, string>? favorites = null, bool silenceOutsideCoverage = false)
    {
        if (profileId is not ("ets2:profile:dlc" or "ets2:profile:quper-260")) throw new ArgumentException("Unsupported profile");
        ProfileId = profileId;
        SilenceOutsideCoverage = silenceOutsideCoverage;
        Cities = Array.AsReadOnly(cities.ToArray()); Regions = Array.AsReadOnly(regions.ToArray());
        Stations = Array.AsReadOnly(stations.ToArray());
        _ = CoverageCalculator.Evaluate(new(0, 0), Cities, Regions, Stations);
        var keys = Stations.ToDictionary(s => s.Id, s => streamKeys is null ? s.Id : streamKeys[s.Id], StringComparer.Ordinal);
        if (keys.Values.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("Empty stream key");
        StreamKeys = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(keys);
        Favorites = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(
            favorites is null ? [] : new Dictionary<string, string>(favorites, StringComparer.Ordinal));
    }

    public HashSet<string> ExpandNetworkFavorites(IReadOnlySet<string> ids)
    {
        var networks = Stations.Where(s => s.Network is not null && ids.Contains(s.Id)).Select(s => s.Network!).ToHashSet();
        return Stations.Where(s => ids.Contains(s.Id) || s.Network is not null && networks.Contains(s.Network))
            .Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
    }

    public RadioMap WithFavorites(IReadOnlyDictionary<string, string> favorites) =>
        new(ProfileId, Cities, Regions, Stations, StreamKeys, favorites, SilenceOutsideCoverage);

    // The caller must verify the complete immutable package before creating the projection.
    public static RadioMap FromPreparedProjection(ApproximateMapProjection projection,
        IReadOnlyDictionary<string, string> streamKeys, IReadOnlyDictionary<string, string>? favorites = null)
        => new(projection.ProfileId, projection.Cities, projection.Regions, projection.Stations, streamKeys, favorites);
}
