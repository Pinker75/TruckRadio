using System.Text.Json;
using TruckRadio.Application;
using TruckRadio.Data;
using TruckRadio.Domain;

internal static class WorldReleaseChecks
{
    private const string SouthAfrica = "ets2:region:south-africa";

    public static object Run(CatalogPackage catalog, RadioMap current, string baselineRoot, string decisionsPath)
    {
        var original = CatalogPackage.Load(Path.Combine(baselineRoot, "data/catalogs/ets2"));
        original = CountryCatalogs.AttachIfPresent(baselineRoot, original);
        var preset = GeographyPreset.Load(Path.Combine(baselineRoot, GeographyPreset.RelativePath), original);
        var japan = JapanGeographyCorrection.Load(Path.Combine(baselineRoot, JapanGeographyCorrection.RelativePath), original);
        var baseline = japan.Apply(original.CreateMap(preset.ProfileId, preset.ArrayIds), original);
        Require(catalog.Snapshot == original.Snapshot && current.ProfileId == baseline.ProfileId, "Same catalog and profile");
        using var doc = JsonDocument.Parse(File.ReadAllText(decisionsPath));
        var review = doc.RootElement;
        Require(review.GetProperty("snapshot").GetString() == catalog.Snapshot, "Matching rollout snapshot");
        var decisions = review.GetProperty("decisions").EnumerateArray().ToDictionary(row => row.GetProperty("id").GetString()!);
        var expectedCities = baseline.Cities.Select(city => decisions.TryGetValue(city.Id, out var decision)
                ? city with { RelativeRadius = decision.GetProperty("expected").GetDouble() } : city)
            .Where(city => city.RelativeRadius > 0).OrderBy(city => city.Id).ToArray();
        Require(decisions.Keys.All(id => baseline.Cities.Any(city => city.Id == id)), "Every reviewed ID present in baseline");
        Require(baseline.Cities.All(city => !decisions.TryGetValue(city.Id, out var decision) ||
            city.RelativeRadius == decision.GetProperty("previous").GetDouble()), "Baseline coefficients match the review");
        Require(expectedCities.SequenceEqual(current.Cities.Where(city => city.RegionId != SouthAfrica).OrderBy(city => city.Id)),
            "Every baseline city matches its approved radius, identity and coordinates, including Japan and Iceland");

        var excluded = decisions.Values.Where(row => row.GetProperty("action").GetString() == "exclude")
            .Select(row => row.GetProperty("regionId").GetString()!).ToHashSet();
        Require(excluded.SetEquals(["ets2:region:christmas","ets2:region:halloween"]), "Both fictional regions covered");
        Require(current.Stations.All(station => !excluded.Contains(station.RegionId)) &&
            catalog.Stations.All(station => !excluded.Contains(station.RegionId)), "Fictional stations absent in Auto and Manual");
        var previousStations = baseline.Stations.Where(station => !excluded.Contains(station.RegionId)).ToDictionary(station => station.Id);
        var currentStations = current.Stations.Where(station => station.RegionId != SouthAfrica).ToDictionary(station => station.Id);
        Require(previousStations.Keys.ToHashSet().SetEquals(currentStations.Keys), "Existing station IDs preserved");
        foreach(var (id, station) in previousStations)
        {
            var updated = currentStations[id];
            Require(station.RegionId == updated.RegionId && station.Playable == updated.Playable &&
                station.RelativeRadius == updated.RelativeRadius &&
                (station.CityIds is null && updated.CityIds is null ||
                 station.CityIds is not null && updated.CityIds is not null && station.CityIds.SequenceEqual(updated.CityIds)) &&
                baseline.StreamKeys[id] == current.StreamKeys[id], $"Station links and stream preserved: {id}");
        }
        Require(baseline.Regions.SequenceEqual(current.Regions.Where(region => region.Id != SouthAfrica)),
            "Existing region multipliers preserved");
        var manual = catalog.CreateMap("ets2:profile:dlc", []);
        Require(manual.Cities.Count == 0 && manual.Stations.Count(station => station.RegionId == SouthAfrica) == 9 &&
            manual.Stations.All(station => !excluded.Contains(station.RegionId)), "Playable South Africa in Manual without telemetry");
        var southAfrica = current.Stations.Where(station => station.RegionId == SouthAfrica).ToArray();
        var africanCenters = current.Cities.Where(city => city.RegionId == SouthAfrica).ToArray();
        Require(southAfrica.Length == 9 && africanCenters.Length == 82 &&
            southAfrica.All(station => station.Playable && station.CityIds is {Count:>0}) &&
            southAfrica.SelectMany(station => station.CityIds!).Order().SequenceEqual(africanCenters.Select(city => city.Id).Order()),
            "Every South African center has a playable local or regional station");

        string[] controls = ["berlin", "kobenhavn", "tartu", "malatya", "winterland", "halloween", "capetown"];
        var coverage = controls.Select(token =>
        {
            var point = current.Cities.FirstOrDefault(city => city.GameName == token) ??
                baseline.Cities.FirstOrDefault(city => city.GameName == token);
            if(point is null)return null;
            var position = new WorldPosition(point.X, point.Z);
            return new { token, before = AudibleAt(position, baseline), after = AudibleAt(position, current) };
        }).OfType<object>().ToArray();
        return new { comparedCenters = baseline.Cities.Count, checkedDecisions = decisions.Count,
            existingStations = previousStations.Count, southAfricanCenters = africanCenters.Length,
            southAfricanStations = southAfrica.Length, manualWithoutTelemetry = true, coverage };
    }

    private static int AudibleAt(WorldPosition point, RadioMap map) =>
        CoverageCalculator.Evaluate(point, map.Cities, map.Regions, map.Stations).AvailableStations.Count;

    private static void Require(bool condition, string message)
    {
        if(!condition)throw new InvalidDataException(message);
    }
}
