using System.Text.Json;
using TruckRadio.Application;
using TruckRadio.Data;
using TruckRadio.Domain;

internal static class InventoryReleaseChecks
{
    public static object Run(string root, CatalogPackage catalog, RadioMap current, string baselineRoot)
    {
        var baselineCatalog = CountryCatalogs.AttachIfPresent(baselineRoot,
            CatalogPackage.Load(Path.Combine(baselineRoot, "data/catalogs/ets2")));
        var preset = GeographyPreset.Load(Path.Combine(baselineRoot, GeographyPreset.RelativePath), baselineCatalog);
        var japan = JapanGeographyCorrection.Load(Path.Combine(baselineRoot, JapanGeographyCorrection.RelativePath), baselineCatalog);
        var baseline = japan.Apply(baselineCatalog.CreateMap(preset.ProfileId, preset.ArrayIds), baselineCatalog);
        Require(catalog.Snapshot == baselineCatalog.Snapshot && current.ProfileId == baseline.ProfileId, "Snapshot and profile");
        var previous = baseline.Cities.ToDictionary(city => city.Id);
        var actual = current.Cities.ToDictionary(city => city.Id);
        Require(previous.Values.All(city => actual.TryGetValue(city.Id, out var after) && city == after),
            "Preserve existing centers, radii, and positions");

        static Dictionary<string, JsonElement> ReadRows(string folder, string property) =>
            Directory.GetFiles(Path.Combine(folder, CountryCatalogs.RelativePath), "*.json")
                .SelectMany(path =>
                {
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
                    return doc.RootElement.GetProperty(property).EnumerateArray().Select(row => row.Clone()).ToArray();
                }).ToDictionary(row => row.GetProperty("id").GetString()!);
        var oldRows = ReadRows(baselineRoot, "cities");
        var newRows = ReadRows(root, "cities");
        Require(oldRows.All(pair => newRows.TryGetValue(pair.Key, out var row) && JsonElement.DeepEquals(pair.Value, row)),
            "Every previous city record is present and identical");
        var additions = newRows.Where(pair => !oldRows.ContainsKey(pair.Key)).ToArray();
        var newCenters = new Dictionary<string, CoverageCity>();
        int zeros = 0;
        foreach (var (id, row) in additions)
        {
            Require(row.GetProperty("operation").GetString() == "add", $"New operation for {id}");
            var population = row.GetProperty("population");
            double radius = row.GetProperty("specialObject").GetBoolean() || row.TryGetProperty("populationUpperBound", out _)
                ? 0 : PopulationRadius.CityMultiplier(population.ValueKind == JsonValueKind.Null ? null : population.GetInt64());
            if (radius == 0)
            {
                Require(!actual.ContainsKey(id), $"Zero-radius record {id}");
                zeros++;
                continue;
            }
            var city = actual[id];
            Require(city.RelativeRadius == radius && city.RegionId == row.GetProperty("regionId").GetString() &&
                    city.GameName == row.GetProperty("gameName").GetString() &&
                    city.X == row.GetProperty("x").GetDouble() && city.Z == row.GetProperty("z").GetDouble(),
                $"New center matches data for {id}");
            newCenters.Add(id, city);
        }
        Require(actual.Keys.ToHashSet().SetEquals(previous.Keys.Concat(newCenters.Keys)), "No extra or missing runtime centers");
        Require(baseline.Regions.All(current.Regions.Contains), "Existing region parameters");
        var stationMap = current.Stations.ToDictionary(station => station.Id);
        foreach (var old in baseline.Stations)
        {
            var station = stationMap[old.Id];
            Require(station.RegionId == old.RegionId && station.Playable == old.Playable && station.RelativeRadius == old.RelativeRadius &&
                current.StreamKeys[station.Id] == baseline.StreamKeys[old.Id], $"Existing station or stream changed for {old.Id}");
            Require(old.CityIds is null && station.CityIds is null ||
                    old.CityIds is not null && station.CityIds is not null &&
                    old.CityIds.ToHashSet().SetEquals(station.CityIds.Where(id => !newCenters.ContainsKey(id))),
                $"Existing station assignments changed for {old.Id}");
        }
        var previousStationRows = ReadRows(baselineRoot, "stations");
        var stationRows = ReadRows(root, "stations");
        Require(previousStationRows.All(pair => stationRows.TryGetValue(pair.Key, out var row) && JsonElement.DeepEquals(pair.Value, row)),
            "Every previous station record is present and identical");
        var newStationIds = stationRows.Keys.Except(previousStationRows.Keys).ToHashSet();
        var manual = catalog.CreateMap("ets2:profile:dlc", []);
        var manualStations = manual.Stations.Select(station => station.Id).ToHashSet();
        Require(newStationIds.All(id => manualStations.Contains(id) && stationMap[id].Playable &&
            stationMap[id].CityIds is { Count: > 0 }), "New stations available in Manual and assigned for Auto");
        Require(current.Cities.All(c => c.RegionId is not ("ets2:region:christmas" or "ets2:region:halloween")),
            "Fictional seasonal centers excluded");

        int audioTests = 0;
        var routes = new List<object>();
        foreach (var city in newCenters.Values)
        {
            var point = new WorldPosition(city.X, city.Z);
            var reception = CoverageCalculator.Evaluate(point, current.Cities, current.Regions, current.Stations);
            Require(reception.AvailableStations.Any(station => station.RegionId == city.RegionId &&
                reception.ForStation(station) is { Q: 0 }), $"No full-signal local station at {city.GameName} ({city.RegionId})");
            var coordinator = new RadioCoordinator(current, _ => 0);
            for (long tick = 250; tick <= 750; tick += 250)
                coordinator.Dispatch(tick, new Frames([new("ets2", "1.61", 1, "inventory-test", "fixture",
                    tick, tick, true, false, true, point.X, point.Z)]));
            coordinator.Dispatch(751, new SetAuto());
            var state = coordinator.Dispatch(752, new Play());
            Require(state.StationId is not null && state.Q is double q && ReceptionCalculator.Signal(q) == 1,
                $"Auto does not start with full signal at {city.GameName}: {state.Reason}");
            audioTests++;
            if (city.GameName is "krasnoobsk" or "salym" or "georgemy" or "centralarea" or "cairo" or "stjons")
            {
                int before = CoverageCalculator.Evaluate(point, baseline.Cities, baseline.Regions, baseline.Stations).AvailableStations.Count;
                routes.Add(new { city.GameName, city.RegionId, before, after = reception.AvailableStations.Count, state.StationId });
            }
        }

        return new { previousCenters = previous.Count, newCenters = newCenters.Count, zeroRadius = zeros,
            newStations = newStationIds.Count, simulatedAutoAtNewCenters = audioTests, coverage = routes };
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
