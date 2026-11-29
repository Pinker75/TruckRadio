using System.Text.Json;

namespace TruckRadio.Domain;

/// <summary>Explicit laboratory projection of a previously integrity-validated schema-v1 catalogue.</summary>
public sealed record DiagnosticCatalogProjection(IReadOnlyList<CoverageCity> Cities,
    IReadOnlyList<CoverageRegion> Regions, IReadOnlyList<RadioCandidate> Stations)
{
    public bool AutomaticSelectionAllowed => false;
    public string Verification => "unverified";
}

/// <summary>Explicit selection for approximate Auto; never a certification of map coordinates.</summary>
public sealed record ApproximateMapProjection(string ProfileId, IReadOnlyList<string> ArrayIds,
    IReadOnlyList<CoverageCity> Cities, IReadOnlyList<CoverageRegion> Regions, IReadOnlyList<RadioCandidate> Stations)
{
    public bool AutomaticSelectionAllowed => true;
    public string Verification => "unverified";
}

public static class CatalogProjection
{
    // Caller first validates the entire package with the importer verifier. No arrays are inferred
    // from family candidates: these include mutually exclusive historic map versions.
    public static ApproximateMapProjection ReadForApproximateAuto(JsonElement catalog, string profileId,
        IReadOnlyList<string> orderedArrayIds)
    {
        if (ConfiguredProfileStatus(catalog, profileId) != "available-approximate-auto")
            throw new ArgumentException("Unsupported or invalid approximate profile");
        if (orderedArrayIds.Count == 0) throw new ArgumentException("Explicit nonempty array selection required");
        var projection = ReadForDiagnosticPreview(catalog, orderedArrayIds);
        if (projection.Cities.Count == 0) throw new ArgumentException("Selected geography is empty");
        return new(profileId, Array.AsReadOnly(orderedArrayIds.ToArray()), projection.Cities,
            projection.Regions, projection.Stations);
    }

    // Package hashes, ledger and source provenance must be checked by the package loader first.
    // This deliberately named diagnostic API does not turn a catalogue into a certified profile.
    public static DiagnosticCatalogProjection ReadForDiagnosticPreview(JsonElement catalog, IReadOnlyList<string> arrayIds)
    {
        if (catalog.GetProperty("schemaVersion").GetInt32() != 1 || catalog.GetProperty("game").GetString() != "ets2")
            throw new ArgumentException("Unsupported catalogue version/game");
        var regions = catalog.GetProperty("regions").EnumerateArray().Select(r => new CoverageRegion(
            RequiredString(r, "id"), r.GetProperty("relativeRadius").GetDouble())).ToArray();
        var cityRows = catalog.GetProperty("cities").EnumerateArray().ToDictionary(r => RequiredString(r, "id"), StringComparer.Ordinal);
        var arrays = catalog.GetProperty("cityArrays").EnumerateArray().ToDictionary(r => RequiredString(r, "id"), StringComparer.Ordinal);
        if (arrayIds.Distinct(StringComparer.Ordinal).Count() != arrayIds.Count)
            throw new ArgumentException("Repeated array selection");
        var cities = new List<CoverageCity>();
        foreach (var id in arrayIds)
        {
            if (!arrays.TryGetValue(id, out var array)) throw new ArgumentException("Unknown array selection");
            foreach (var cityId in array.GetProperty("cityIds").EnumerateArray())
            {
                var row = cityRows[cityId.GetString()!];
                if (RequiredString(row, "arrayId") != id) throw new ArgumentException("City array reference mismatch");
                cities.Add(new(RequiredString(row, "id"), RequiredString(row, "gameName"), RequiredString(row, "regionId"),
                    row.GetProperty("x").GetDouble(), row.GetProperty("z").GetDouble(),
                    row.GetProperty("relativeRadius").GetDouble(), row.GetProperty("relativeWhitenoise").GetDouble()));
            }
        }
        var stationRows = catalog.GetProperty("stations").EnumerateArray().ToDictionary(r => RequiredString(r, "id"), StringComparer.Ordinal);
        var stations = new List<RadioCandidate>();
        foreach (var link in catalog.GetProperty("regionStations").EnumerateArray()
            .OrderBy(l => RequiredString(l, "regionId"), StringComparer.Ordinal)
            .ThenBy(l => l.GetProperty("order").GetInt32()))
        {
            var id = RequiredString(link, "stationId");
            var row = stationRows[id];
            var raw = row.GetProperty("provenance").GetProperty("raw");
            // Schema-v1 links carry normalized radius=1 for an omitted source property.
            // The raw presence flag is essential: in the source, omitted means no station-specific limit.
            double? limit = raw.TryGetProperty("relative_radius", out var radius) ? radius.GetDouble() : null;
            if (limit is double explicitLimit && explicitLimit != link.GetProperty("relativeRadius").GetDouble())
                throw new ArgumentException("Station radius provenance mismatch");
            var region = RequiredString(link, "regionId");
            if (region == "ets2:region:global") region = "global";
            stations.Add(new(id, region, row.GetProperty("playableCandidate").GetBoolean() &&
                RequiredString(row, "kind") == "station", limit));
        }
        return new(Array.AsReadOnly(cities.ToArray()), Array.AsReadOnly(regions), Array.AsReadOnly(stations.ToArray()));
    }

    public static string ConfiguredProfileStatus(JsonElement catalog, string profileId)
    {
        if (catalog.GetProperty("schemaVersion").GetInt32() != 1) return "unsupported-schema";
        if (RequiredString(catalog, "game") != "ets2") return "unsupported-game";
        if (profileId is not ("ets2:profile:dlc" or "ets2:profile:quper-260")) return "unknown-or-duplicate-profile";
        var matches = catalog.GetProperty("mapProfiles").EnumerateArray().Where(p => RequiredString(p, "id") == profileId).ToArray();
        if (matches.Length != 1) return "unknown-or-duplicate-profile";
        if (RequiredString(matches[0], "game") != "ets2" || RequiredString(matches[0], "gameVersion") != "1.61")
            return "unsupported-game-version";
        // Preserve schema-v1 import metadata. Approximate runtime use does not rewrite certification.
        if (matches[0].GetProperty("enabled").GetBoolean() || RequiredString(matches[0], "verification") != "unverified")
            return "invalid-profile-certification";
        return "available-approximate-auto";
    }

    private static string RequiredString(JsonElement row, string key) => row.GetProperty(key).GetString()
        ?? throw new ArgumentException("Null " + key);
}
