// Coverage formula and legacy ordering adapted from ETS2 Local Radio:
// https://github.com/Koenvh1/ets2-local-radio, commit 58596d4dcc2eca65694ece5cd22300f18f3d8cda.
// Koenvh1 and contributors. Derivative file under MPL-2.0; see LICENSE.md.
namespace TruckRadio.Domain;

public sealed record WorldPosition(double X, double Z);
public sealed record CoverageSettings(double BaseRadius = 7500, double SwitchThreshold = 0.15);
public sealed record CoverageRegion(string Id, double RelativeRadius = 1, bool AllowNearestFallback = true);
public sealed record CoverageCity(string Id, string GameName, string RegionId, double X, double Z,
    double RelativeRadius = 1, double RelativeWhitenoise = 1);
public sealed record RadioCandidate(string Id, string RegionId, bool Playable = true, double? RelativeRadius = null, IReadOnlyList<string>? CityIds = null, string? Network = null);
public sealed record RegionReception(string RegionId, double? Distance, double Q, string? CityId,
    bool IsWithinCoverage, bool IsNearestFallback);
public sealed record CoverageResult(IReadOnlyList<RegionReception> Regions, CoverageCity? NearestCity,
    string? BestRegionId, IReadOnlyList<RadioCandidate> AvailableStations)
{
    public IReadOnlyDictionary<string,RegionReception> StationReceptions {get;init;}=new Dictionary<string,RegionReception>();
    public RegionReception? ForStation(RadioCandidate station)=>StationReceptions.TryGetValue(station.Id,out var reception)
        ?reception:station.CityIds is null?Regions.FirstOrDefault(r=>r.RegionId==station.RegionId):null;
}
public sealed record SelectionRecommendation(bool ShouldSwitch, string? RegionId, string? StationId, string Reason);

/// <summary>Pure calculations over explicitly supplied data. Does not certify map compatibility.</summary>
public static class CoverageCalculator
{
    public static CoverageResult Evaluate(WorldPosition position, IReadOnlyList<CoverageCity> cities,
        IReadOnlyList<CoverageRegion> regions, IReadOnlyList<RadioCandidate> stations, CoverageSettings? settings = null, string? currentStationId = null)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(cities);
        ArgumentNullException.ThrowIfNull(regions);
        ArgumentNullException.ThrowIfNull(stations);
        settings ??= new();
        Finite(position.X, nameof(position.X));
        Finite(position.Z, nameof(position.Z));
        Positive(settings.BaseRadius, nameof(settings.BaseRadius));
        Finite(settings.SwitchThreshold, nameof(settings.SwitchThreshold));
        if (settings.SwitchThreshold < 0) throw new ArgumentOutOfRangeException(nameof(settings.SwitchThreshold));
        Unique(regions.Select(r => r.Id), "region");
        Unique(cities.Select(c => c.Id), "city");
        Unique(stations.Select(s => s.Id), "station");
        var regionMap = regions.ToDictionary(r => r.Id, StringComparer.Ordinal);
        foreach (var region in regions) Positive(region.RelativeRadius, "region radius");
        foreach (var station in stations)
        {
            if (station.RegionId != "global" && !regionMap.ContainsKey(station.RegionId))
                throw new ArgumentException("Unknown station region: " + station.RegionId);
            if (station.RelativeRadius is double radius) Positive(radius, "station radius");
        }

        // Explicit insertion order: first city in a region establishes its tie position.
        var receptions = new List<RegionReception> { new("global", null, 0, null, false, false) };
        var regionIndices = new Dictionary<string, int>(StringComparer.Ordinal) { ["global"] = 0 };
        CoverageCity? nearest = null;
        var nearestDistance = double.PositiveInfinity;
        CoverageCity? fallback = null;
        double fallbackDistance = double.PositiveInfinity, fallbackQ = 0;
        var cityReceptions=new Dictionary<string,RegionReception>(StringComparer.Ordinal);
        foreach (var city in cities)
        {
            Name(city.GameName, "gameName");
            if (city.RegionId == "global" || !regionMap.TryGetValue(city.RegionId, out var region))
                throw new ArgumentException("Unknown/reserved city region: " + city.RegionId);
            Finite(city.X, "city X");
            Finite(city.Z, "city Z");
            Positive(city.RelativeRadius, "city radius");
            Positive(city.RelativeWhitenoise, "city whitenoise");
            var dx = position.X - city.X;
            var dz = position.Z - city.Z;
            var distance = Math.Sqrt(dx * dx + dz * dz);
            Finite(distance, "distance overflow");
            // Keep the source operation order, including sequential division.
            var q = distance / settings.BaseRadius / region.RelativeRadius / city.RelativeRadius * city.RelativeWhitenoise;
            Finite(q, "reception overflow");
            if(region.AllowNearestFallback&&distance<fallbackDistance) {
                fallback=city;fallbackDistance=distance;fallbackQ=q;
            }
            var radius = settings.BaseRadius * region.RelativeRadius * city.RelativeRadius;
            Positive(radius, "effective radius overflow/underflow");
            bool within=ReceptionCalculator.Signal(q)>0;
            cityReceptions.Add(city.Id,new(city.RegionId,distance,q,city.Id,within,false));
            if (distance < nearestDistance)
            {
                nearest = city;
                nearestDistance = distance;
            }
            if (!within) continue; // Visibility follows the same signal used by the indicator and audio.
            var reception = new RegionReception(city.RegionId, distance, q, city.Id, true, false);
            if (!regionIndices.TryGetValue(city.RegionId, out var index))
            {
                regionIndices.Add(city.RegionId, receptions.Count);
                receptions.Add(reception);
            }
            else if (receptions[index].Q > q)
            {
                receptions[index] = reception; // Equal q retains the first city of this region.
            }
        }
        if (fallback is not null && !regionIndices.ContainsKey(fallback.RegionId))
            receptions.Add(new(fallback.RegionId, fallbackDistance, fallbackQ, fallback.Id, false, true));
        RegionReception? best = null;
        foreach (var reception in receptions)
            if ((reception.IsWithinCoverage || reception.IsNearestFallback) && (best is null || reception.Q <= best.Q))
                best = reception; // Equal q across regions: later region, as in the source.
        var byRegion = receptions.ToDictionary(r => r.RegionId, StringComparer.Ordinal);
        var stationReceptions=new Dictionary<string,RegionReception>(StringComparer.Ordinal);
        RegionReception ApplyStationLimit(RegionReception source,RadioCandidate station) {
            double q=source.Q;
            if(station.RelativeRadius is double limit&&source.Distance is double distance)
                q=Math.Max(q,distance/settings.BaseRadius/limit*Math.Sqrt(1.15));
            return source with{Q=q,IsWithinCoverage=ReceptionCalculator.Signal(q)>0};
        }
        foreach(var station in stations) {
            RegionReception? own=null;
            if(station.CityIds is null&&station.RelativeRadius is null)byRegion.TryGetValue(station.RegionId,out own);
            var candidates=station.CityIds??(station.RelativeRadius is null?[]:cityReceptions.Values.Where(c=>c.RegionId==station.RegionId).Select(c=>c.CityId!).ToArray());
            foreach(var id in candidates) {
                if(!cityReceptions.TryGetValue(id,out var candidate)||candidate.RegionId!=station.RegionId)continue;
                candidate=ApplyStationLimit(candidate,station);
                if(own is null||candidate.IsWithinCoverage&&!own.IsWithinCoverage||candidate.IsWithinCoverage==own.IsWithinCoverage&&candidate.Q<own.Q)own=candidate;
            }
            if(own is not null) {
                stationReceptions.Add(station.Id,own with{
                    IsNearestFallback=station.CityIds is null?own.IsNearestFallback:fallback?.Id==own.CityId});
            }
        }
        var available = stations.Where(station =>
        {
            return station.Playable&&stationReceptions.TryGetValue(station.Id,out var reception)&&ReceptionCalculator.Signal(reception.Q)>0;
        }).ToArray();
        // Keep the tuned feed on a signal tie. For a fresh selection use the better raw reception.
        var winners = available.Where(s => s.Network is not null)
            .GroupBy(s => s.Network!, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(s => ReceptionCalculator.Signal(stationReceptions[s.Id].Q))
                .ThenByDescending(s => s.Id == currentStationId)
                .ThenBy(s => stationReceptions[s.Id].Q)
                .ThenBy(s => s.Id, StringComparer.Ordinal).First().Id)
            .ToHashSet(StringComparer.Ordinal);
        available = available.Where(s => s.Network is null || winners.Contains(s.Id)).ToArray();
        return new(Array.AsReadOnly(receptions.OrderBy(r => r.Distance ?? double.PositiveInfinity).ToArray()),
            nearest, best?.RegionId, Array.AsReadOnly(available)){StationReceptions=stationReceptions};
    }

    /// <summary>Recommendation only; no timers, sessions, playback or mutable Auto/Manual state.</summary>
    public static SelectionRecommendation Recommend(CoverageResult result, string? currentRegion,
        string? lastRecommendedRegion, IReadOnlyDictionary<string, string>? favorites = null,
        CoverageSettings? settings = null, bool automaticMode = true)
    {
        ArgumentNullException.ThrowIfNull(result);
        settings ??= new();
        Finite(settings.SwitchThreshold, "threshold");
        if (settings.SwitchThreshold < 0) throw new ArgumentOutOfRangeException(nameof(settings));
        if (!automaticMode) return new(false, result.BestRegionId, null, "manual-mode");
        var best = result.Regions.FirstOrDefault(r => r.RegionId == result.BestRegionId &&
            (r.IsWithinCoverage || r.IsNearestFallback));
        if (best is null) return new(false, null, null, "no-covered-region");
        var eligible = result.AvailableStations.Where(s => s.RegionId == best.RegionId).ToArray();
        if (eligible.Length == 0) return new(false, best.RegionId, null, "no-playable-local-station");
        var current = result.Regions.FirstOrDefault(r => r.RegionId == currentRegion &&
            (r.IsWithinCoverage || r.IsNearestFallback || r.RegionId == "global"));
        var shouldSwitch = current is null || (best.Q + settings.SwitchThreshold < current.Q && lastRecommendedRegion != best.RegionId);
        if (!shouldSwitch) return new(false, best.RegionId, null, "hold-current");
        RadioCandidate? selected = null;
        if (favorites is not null && favorites.TryGetValue(best.RegionId, out var favorite))
            selected = eligible.FirstOrDefault(s => s.Id == favorite);
        selected ??= eligible[0];
        return new(true, best.RegionId, selected.Id, "recommendation-only");
    }

    private static void Unique(IEnumerable<string> ids, string kind)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            Name(id, kind);
            if (!set.Add(id)) throw new ArgumentException("Duplicate " + kind + " ID: " + id);
        }
    }
    private static void Name(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Empty " + name);
    }
    private static void Finite(double value, string name)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(name, "Finite number required");
    }
    private static void Positive(double value, string name)
    {
        Finite(value, name);
        if (value <= 0) throw new ArgumentOutOfRangeException(name, "Positive number required");
    }
}
