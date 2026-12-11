using System.Text.Json;
using TruckRadio.Domain;
using static TruckRadio.Data.JsonContract;

namespace TruckRadio.Data;

public sealed partial class CatalogPackage
{
    public static CatalogPackage AttachPreparedMapIfPresent(string root, CatalogPackage package)
    {
        var directory = Path.Combine(root, "data", "map-profiles");
        if (!Directory.Exists(directory)) return package;
        try {
            return new(package.catalog, package.Snapshot, prepared: PreparedMap.Load(directory, package.catalog.GetProperty("stations").EnumerateArray()
                .Select(s => S(s, "id")).ToHashSet(StringComparer.Ordinal)));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException or OverflowException or FormatException) {
            throw new InvalidDataException("Профиль покрытия отсутствует, повреждён или несовместим. Проверьте локальный пакет данных.", e);
        }
    }

    private sealed record PreparedMap(CoverageCity[] Cities, CoverageRegion[] Regions, StationEntry[] Stations, RadioCandidate[] Candidates)
    {
        internal const string Selection = "ets2:profile:quper-260";
        private static readonly string[] Files = [
            "cities.json", "legacy-links.json", "references.json", "identity-review.json",
            "profile.json", "station-catalog.json", "profile-assignments.json", "projection.json"
        ];

        internal static PreparedMap Load(string directory, HashSet<string> upstreamIds)
        {
            var pointer = Parse(ReadBounded(Path.Combine(directory, "current.json"), 4096));
            Require(pointer.GetProperty("schemaVersion").GetInt32() == 1);
            string snapshot = S(pointer, "snapshot");
            Require(IsHash(snapshot));
            string folder = Path.Combine(directory, "snapshots", snapshot);
            var manifest = ReadBounded(Path.Combine(folder, "manifest.json"), 4096);
            Require(Hash(manifest) == snapshot);
            var header = Parse(manifest);
            Require(header.GetProperty("schemaVersion").GetInt32() == 1);
            var hashes = header.GetProperty("sha256");
            Require(hashes.EnumerateObject().Select(p => p.Name).ToHashSet().SetEquals(Files));
            JsonElement projection = default;
            foreach (var name in Files) {
                var bytes = ReadBounded(Path.Combine(folder, name), 64 * 1024 * 1024);
                Require(Hash(bytes) == S(hashes, name));
                if (name == "projection.json") projection = Parse(bytes);
            }
            Require(projection.GetProperty("schemaVersion").GetInt32() == 1
                && S(projection, "compatibleLegacySelection") == Selection
                && S(projection, "profileId").StartsWith("prepared:", StringComparison.Ordinal));
            var regions = projection.GetProperty("regions").EnumerateArray()
                .Select(r => new CoverageRegion(S(r, "id"), r.GetProperty("relativeRadius").GetDouble())).ToArray();
            var cities = projection.GetProperty("coverageCities").EnumerateArray().Select(c => new CoverageCity(
                S(c, "id"), S(c, "gameName"), S(c, "regionId"), c.GetProperty("x").GetDouble(), c.GetProperty("z").GetDouble(),
                c.GetProperty("relativeRadius").GetDouble(), c.GetProperty("relativeWhitenoise").GetDouble())).ToArray();
            var stations = new List<StationEntry>();
            var candidates = new List<RadioCandidate>();
            var cityRegions = cities.ToDictionary(c => c.Id, c => c.RegionId, StringComparer.Ordinal);
            var regionIds = regions.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var row in projection.GetProperty("stations").EnumerateArray()) {
                string id = S(row, "id"), region = S(row, "regionId");
                var address = row.GetProperty("address").GetString();
                bool playable = row.GetProperty("playableCandidate").GetBoolean();
                Require(regionIds.Contains(region) && (address is null ? !playable : ValidUrl(address)));
                var scope = row.GetProperty("cityIds");
                string[]? ids = scope.ValueKind == JsonValueKind.Null ? null :
                    scope.EnumerateArray().Select(c => c.GetString() ?? throw new InvalidDataException()).ToArray();
                Require(ids is null || ids.All(c => cityRegions.TryGetValue(c, out var owner) && owner == region));
                var radius = row.GetProperty("relativeRadius");
                stations.Add(new(id, S(row, "name"), region, S(row, "regionName"), address, playable));
                candidates.Add(new(id, region, playable, radius.ValueKind == JsonValueKind.Null ? null : radius.GetDouble(), ids));
            }
            var networks = stations.Where(s => !upstreamIds.Contains(s.Id))
                .GroupBy(s => string.Join(" ", s.Name.Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant())
                .Where(group => group.Count() > 1)
                .SelectMany(group => group.Select(s => (s.Id, Network: group.Key)))
                .ToDictionary(pair => pair.Id, pair => pair.Network, StringComparer.Ordinal);
            candidates = candidates.Select(s => s with { Network = networks.GetValueOrDefault(s.Id) }).ToList();
            Require(cities.Length > 0 && candidates.Count > 0);
            _ = CoverageCalculator.Evaluate(new(0, 0), cities, regions, candidates);
            return new(cities, regions, stations.ToArray(), candidates.ToArray());
        }
    }
}
