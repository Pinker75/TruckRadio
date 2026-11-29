using System.Text.Json;
using System.Text.Json.Nodes;
using TruckRadio.Domain;

if (args.Length is not (1 or 2)) throw new ArgumentException("Pass workspace root and optional laboratory directory");
var root = Path.GetFullPath(args[0]);
var lab = args.Length == 2 ? Path.GetFullPath(args[1]) : Path.Combine(root, "lab/stage2d");
if (!lab.StartsWith(Path.Combine(root, "lab") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("Evidence directory must stay inside workspace lab");
var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
using var casesDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "tests/geography/cases.json")));
using var oracleDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(lab, "upstream-oracle.json")));
var oracle = oracleDoc.RootElement.GetProperty("outputs").EnumerateArray().ToDictionary(e => Text(e, "id"));
var comparisons = new List<object>();
int parity = 0, expectedDifferences = 0, invariantCount = 0;
foreach (var c in casesDoc.RootElement.GetProperty("cases").EnumerateArray())
{
    var id = Text(c, "id");
    var cities = c.GetProperty("cities").EnumerateArray().Select(v => new CoverageCity(Text(v, "id"), Text(v, "gameName"), Text(v, "regionId"),
        Number(v, "x"), Number(v, "z"), Number(v, "relativeRadius"), Number(v, "relativeWhitenoise"))).ToArray();
    var regions = c.GetProperty("regions").EnumerateArray().Select(v => new CoverageRegion(Text(v, "id"), Number(v, "relativeRadius"))).ToArray();
    var stations = c.GetProperty("stations").EnumerateArray().Select(v => new RadioCandidate(Text(v, "id"), Text(v, "regionId"),
        v.GetProperty("playable").GetBoolean(), v.GetProperty("relativeRadius").ValueKind == JsonValueKind.Null ? null : Number(v, "relativeRadius"))).ToArray();
    var position = c.GetProperty("position");
    var settings = new CoverageSettings(Number(c, "baseRadius"), Number(c, "threshold"));
    var result = CoverageCalculator.Evaluate(new(Number(position, "x"), Number(position, "z")), cities, regions, stations, settings);
    var favorites = c.GetProperty("favorites").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
    var decision = CoverageCalculator.Recommend(result, Maybe(c, "currentRegion"), Maybe(c, "lastRecommendedRegion"), favorites, settings);
    var o = oracle[id];
    var capture = o.GetProperty("capture");
    var sourceError = Maybe(o, "error");
    var sourceSelected = o.GetProperty("selected").ValueKind == JsonValueKind.Null ? null : Text(o.GetProperty("selected"), "stationId");
    var sourceBest = capture.ValueKind == JsonValueKind.Null ? null : Text(capture, "bestRegionId");
    var targetVisible = result.AvailableStations.Select(s => s.Id).Order(StringComparer.Ordinal).ToArray();
    var sourceVisible = o.GetProperty("visibleStationIds").EnumerateArray().Select(s => s.GetString()!).Order(StringComparer.Ordinal).ToArray();
    var reason = Maybe(c, "expectedDifference");
    bool signalBoundaryChange=id is "35-both-cities-outside" or "37-unknown-location-fallback" or "38-fallback-station-radius" or "40-fallback-current-region-held" or "41-covered-better-than-nearest-fallback" or "42-fallback-can-beat-noisy-covered-zone";
    if(signalBoundaryChange)reason="Approved signal boundary: zero-signal stations are unavailable.";
    if (capture.ValueKind != JsonValueKind.Null)
    {
        var sourceRegions = capture.GetProperty("regions");
        if(id!="42-fallback-can-beat-noisy-covered-zone")Require(sourceRegions.EnumerateObject().Count() == result.Regions.Count, id + " region count");
        else Require(ReceptionCalculator.Signal(Number(sourceRegions.GetProperty("b"),"whitenoise"))==0&&!result.Regions.Any(r=>r.RegionId=="b"),id+" zero-signal region is excluded");
        foreach (var region in result.Regions)
        {
            var sourceRegion = sourceRegions.GetProperty(region.RegionId);
            Near(Number(sourceRegion, "whitenoise"), region.Q, id + " q");
            if (region.Distance is double d) Near(Number(sourceRegion, "distance"), d, id + " distance");
        }
        Require(Text(capture, "nearestGameName") == result.NearestCity?.GameName, id + " nearest city");
    }
    var differs = sourceError is not null || capture.ValueKind == JsonValueKind.Null || sourceSelected != decision.StationId ||
        sourceBest != result.BestRegionId || !sourceVisible.SequenceEqual(targetVisible);
    if (reason is null)
    {
        Require(!differs, id + " unexpected source/target difference");
        parity++;
    }
    else
    {
        Require(differs, id + " expected difference was not observed");
        expectedDifferences++;
    }
    switch (id)
    {
        case "12-improvement-below-015": Require(!decision.ShouldSwitch, id); break;
        case "13-improvement-exactly-015": Require(!decision.ShouldSwitch, id); break;
        case "14-improvement-above-015": Require(decision.ShouldSwitch, id); break;
        case "17-region-equal-q-later-wins": Require(result.BestRegionId == "b", id); break;
        case "18-region-tie-reversed-input": Require(result.BestRegionId == "a", id); break;
        case "21-favorite-present": Require(decision.StationId == "a2", id); break;
        case "22-favorite-missing": Require(decision.StationId == "a1", id); break;
        case "25-station-radius-exact": Require(decision.StationId == "a2", id); break;
        case "26-station-radius-outside-favorite": Require(decision.StationId == "a1", id); break;
        case "27-station-without-limit-is-not-radius-one": Require(decision.StationId == "a1", id); break;
        case "28-all-stations-invalid":
        case "29-empty-station-region": Require(decision.Reason == "no-playable-local-station", id); break;
        case "31-valid-world-origin": Require(decision.StationId == "a1", id); break;
        case "06-radius-exactly":
        case "07-radius-just-outside":
            Require(decision.ShouldSwitch&&result.Regions.Single(r=>r.RegionId==result.BestRegionId).IsWithinCoverage,id+" positive signal extends beyond nominal radius");break;
        case "35-both-cities-outside":
        case "37-unknown-location-fallback":
            Require(!decision.ShouldSwitch&&result.AvailableStations.All(s=>s.RegionId=="global")&&result.Regions.Single(r=>r.RegionId==result.BestRegionId).IsNearestFallback,id);
            Require(!result.Regions.Single(r => r.RegionId == result.BestRegionId).IsWithinCoverage, id + " radius unchanged"); break;
        case "38-fallback-station-radius": Require(!decision.ShouldSwitch&&decision.Reason=="no-playable-local-station", id); break;
        case "39-fallback-no-playable-station": Require(!decision.ShouldSwitch && decision.Reason == "no-playable-local-station", id); break;
        case "40-fallback-current-region-held": Require(!decision.ShouldSwitch, id); break;
        case "41-covered-better-than-nearest-fallback": Require(result.BestRegionId == "b", id); break;
        case "42-fallback-can-beat-noisy-covered-zone": Require(result.BestRegionId == "a", id); break;
    }
    comparisons.Add(new { id, passed = true, expectedDifference = reason, sourceBest, targetBest = result.BestRegionId,
        sourceSelected, targetSelected = decision.StationId, sourceError, targetVisible, receptions = result.Regions, recommendation = decision });
}

var oneCity = new[] { new CoverageCity("city", "town", "a", 0, 0) };
var oneRegion = new[] { new CoverageRegion("a") };
var oneStation = new[] { new RadioCandidate("station", "a") };
var invariants = new List<string>();
void Rejected(string name, Action action)
{
    bool rejected = false;
    try { action(); } catch (ArgumentException) { rejected = true; }
    Require(rejected, "Expected rejection: " + name);
    invariants.Add(name); invariantCount++;
}
Rejected("nonfinite-position", () => CoverageCalculator.Evaluate(new(double.NaN, 0), oneCity, oneRegion, oneStation));
Rejected("nonfinite-city", () => CoverageCalculator.Evaluate(new(0, 0), [oneCity[0] with { X = double.PositiveInfinity }], oneRegion, oneStation));
Rejected("zero-region-radius", () => CoverageCalculator.Evaluate(new(0, 0), oneCity, [new("a", 0)], oneStation));
Rejected("zero-city-radius", () => CoverageCalculator.Evaluate(new(0, 0), [oneCity[0] with { RelativeRadius = 0 }], oneRegion, oneStation));
Rejected("zero-noise-factor", () => CoverageCalculator.Evaluate(new(0, 0), [oneCity[0] with { RelativeWhitenoise = 0 }], oneRegion, oneStation));
Rejected("negative-station-radius", () => CoverageCalculator.Evaluate(new(0, 0), oneCity, oneRegion, [new("s", "a", true, -1)]));
Rejected("duplicate-city-id", () => CoverageCalculator.Evaluate(new(0, 0), [oneCity[0], oneCity[0]], oneRegion, oneStation));
Rejected("duplicate-region-id", () => CoverageCalculator.Evaluate(new(0, 0), oneCity, [new("a"), new("a")], oneStation));
Rejected("duplicate-station-id", () => CoverageCalculator.Evaluate(new(0, 0), oneCity, oneRegion, [oneStation[0], oneStation[0]]));
Rejected("unknown-city-region", () => CoverageCalculator.Evaluate(new(0, 0), [oneCity[0] with { RegionId = "missing" }], oneRegion, oneStation));
Rejected("unknown-station-region", () => CoverageCalculator.Evaluate(new(0, 0), oneCity, oneRegion, [new("s", "missing")]));
Rejected("negative-threshold", () => CoverageCalculator.Evaluate(new(0, 0), oneCity, oneRegion, oneStation, new(7500, -1)));
Rejected("nonfinite-threshold", () => CoverageCalculator.Evaluate(new(0, 0), oneCity, oneRegion, oneStation, new(7500, double.NaN)));
Rejected("zero-base-radius", () => CoverageCalculator.Evaluate(new(0, 0), oneCity, oneRegion, oneStation, new(0)));
Rejected("distance-overflow", () => CoverageCalculator.Evaluate(new(double.MaxValue, 0), oneCity, oneRegion, oneStation));
var manual = CoverageCalculator.Recommend(CoverageCalculator.Evaluate(new(0, 0), oneCity, oneRegion, oneStation), null, null, automaticMode: false);
Require(!manual.ShouldSwitch && manual.Reason == "manual-mode", "manual recommendation");
invariants.Add("manual-mode-does-not-recommend-switch"); invariantCount++;

using var catalogDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "data/catalogs/ets2/current.json")));
var snapshot = Text(catalogDoc.RootElement, "snapshot");
using var dataDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "data/catalogs/ets2/snapshots", snapshot, "catalog.json")));
var catalog = dataDoc.RootElement;
using var pointsDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "tests/geography/coordinate-candidates.json")));
var pointOutputs = new List<object>();
foreach (var point in pointsDoc.RootElement.GetProperty("points").EnumerateArray())
{
    var profileId = Text(point, "profileId");
    var projection = CatalogProjection.ReadForDiagnosticPreview(catalog, [Text(point, "arrayId")]);
    var own = projection.Cities.Single(c => c.Id == Text(point, "cityId"));
    Near(own.X, Number(point, "x"), "source X"); Near(own.Z, Number(point, "z"), "source Z");
    var coverage = CoverageCalculator.Evaluate(new(own.X, own.Z), projection.Cities, projection.Regions, projection.Stations);
    var reception = coverage.Regions.Single(r => r.RegionId == own.RegionId);
    Near(reception.Q, 0, "center q");
    Require(!projection.AutomaticSelectionAllowed && CatalogProjection.ConfiguredProfileStatus(catalog, profileId) == "available-approximate-auto", "diagnostic stays separate from approximate use");
    pointOutputs.Add(new { id = Text(point, "id"), profileId, cityId = own.Id, gameName = own.GameName,
        arrayId = Text(point, "arrayId"), own.X, own.Z, sourceCoordinatesMatch = true, centerQ = reception.Q,
        gameVersionCompatibilityVerified = false, automaticSelectionAllowed = false });
}
var preview = CatalogProjection.ReadForDiagnosticPreview(catalog, ["ets2:array:cities"]);
Require(preview.Stations.All(s => s.RelativeRadius is null), "omitted source radius remains unrestricted");
invariants.Add("schema-v1-omitted-station-radius-preserved-through-raw-provenance"); invariantCount++;
Require(CatalogProjection.ConfiguredProfileStatus(catalog, "missing-profile") == "unknown-or-duplicate-profile", "unknown profile gate");
invariants.Add("unknown-profile-blocked"); invariantCount++;
Rejected("unknown-array-selection", () => CatalogProjection.ReadForDiagnosticPreview(catalog, ["missing-array"]));
Rejected("duplicate-array-selection", () => CatalogProjection.ReadForDiagnosticPreview(catalog, ["ets2:array:cities", "ets2:array:cities"]));
var reordered = JsonNode.Parse(catalog.GetRawText())!;
var links = reordered["regionStations"]!.AsArray();
var reversedLinks = links.Select(n => n!.DeepClone()).Reverse().ToArray();
links.Clear();
foreach (var link in reversedLinks) links.Add(link);
using var reorderedDoc = JsonDocument.Parse(reordered.ToJsonString());
var reorderedPreview = CatalogProjection.ReadForDiagnosticPreview(reorderedDoc.RootElement, ["ets2:array:cities"]);
Require(preview.Stations.Select(s => s.Id).SequenceEqual(reorderedPreview.Stations.Select(s => s.Id)), "explicit station order survives serialization reorder");
invariants.Add("region-station-order-is-explicit-not-json-array-accident"); invariantCount++;

// Verify the adapter's omitted-vs-explicit radius distinction independently of the pure calculator.
var rawStation = reordered["stations"]!.AsArray()[0]!;
var stationId = rawStation["id"]!.GetValue<string>();
rawStation["provenance"]!["raw"]!["relative_radius"] = 0.5;
var ownLink = links.Single(n => n!["stationId"]!.GetValue<string>() == stationId)!;
ownLink["relativeRadius"] = 0.5;
using var radiusDoc = JsonDocument.Parse(reordered.ToJsonString());
var radiusPreview = CatalogProjection.ReadForDiagnosticPreview(radiusDoc.RootElement, ["ets2:array:cities"]);
Require(radiusPreview.Stations.Single(s => s.Id == stationId).RelativeRadius == 0.5, "explicit source radius is preserved");
invariants.Add("explicit-station-radius-preserved-by-adapter"); invariantCount++;
ownLink["relativeRadius"] = 1.0;
using var badRadiusDoc = JsonDocument.Parse(reordered.ToJsonString());
Rejected("station-radius-provenance-mismatch", () => CatalogProjection.ReadForDiagnosticPreview(badRadiusDoc.RootElement, ["ets2:array:cities"]));

var approximateProfileChecks = new List<object>();
foreach (var profile in new[] { "ets2:profile:dlc", "ets2:profile:quper-260" })
{
    // Explicit test selection, not a proposed real profile's array composition.
    var approximate = CatalogProjection.ReadForApproximateAuto(catalog, profile, ["ets2:array:cities"]);
    Require(approximate.AutomaticSelectionAllowed && approximate.Verification == "unverified", "approximate without certification");
    Require(approximate.ArrayIds.SequenceEqual(new[] { "ets2:array:cities" }), "explicit selection retained");
    approximateProfileChecks.Add(new { profile, automaticSelectionAllowed = true, geographicVerification = approximate.Verification });
}
Rejected("approximate-empty-selection", () => CatalogProjection.ReadForApproximateAuto(catalog, "ets2:profile:dlc", []));
Rejected("approximate-unknown-profile", () => CatalogProjection.ReadForApproximateAuto(catalog, "ats:profile:dlc", ["ets2:array:cities"]));
Rejected("approximate-unknown-array", () => CatalogProjection.ReadForApproximateAuto(catalog, "ets2:profile:dlc", ["missing"]));
Rejected("approximate-duplicate-array", () => CatalogProjection.ReadForApproximateAuto(catalog, "ets2:profile:dlc", ["ets2:array:cities", "ets2:array:cities"]));
var invalidProfile = JsonNode.Parse(catalog.GetRawText())!;
invalidProfile["mapProfiles"]![0]!["enabled"] = true;
using var invalidProfileDoc = JsonDocument.Parse(invalidProfile.ToJsonString());
Rejected("approximate-does-not-accept-false-certification", () => CatalogProjection.ReadForApproximateAuto(invalidProfileDoc.RootElement, "ets2:profile:dlc", ["ets2:array:cities"]));
invalidProfile["mapProfiles"]![0]!["enabled"] = false;
invalidProfile["mapProfiles"]![0]!["gameVersion"] = "1.62";
using var wrongVersionDoc = JsonDocument.Parse(invalidProfile.ToJsonString());
Rejected("approximate-other-game-version", () => CatalogProjection.ReadForApproximateAuto(wrongVersionDoc.RootElement, "ets2:profile:dlc", ["ets2:array:cities"]));
invalidProfile["game"] = "ats";
using var wrongGameDoc = JsonDocument.Parse(invalidProfile.ToJsonString());
Rejected("approximate-other-game", () => CatalogProjection.ReadForApproximateAuto(wrongGameDoc.RootElement, "ets2:profile:dlc", ["ets2:array:cities"]));

var receptionOracle = oracleDoc.RootElement.GetProperty("receptionOutputs").EnumerateArray().ToDictionary(e => Text(e, "id"));
var receptionOutputs = new List<object>();
foreach (var c in casesDoc.RootElement.GetProperty("receptionCases").EnumerateArray())
{
    var levels = ReceptionCalculator.Evaluate(Number(c, "q"), Number(c, "volume"), Number(c, "previousPlayerVolume"),
        Number(c, "randomSample"), c.GetProperty("noiseEnabled").GetBoolean());
    var expected = receptionOracle[Text(c, "id")];
    Near(Number(expected, "noiseVolume"), levels.NoiseVolume, "source noise");
    // Static remains upstream-compatible; station gain/width now follow the approved
    // progressive reception profile, covered by tests/reception-profile.
    if (!c.GetProperty("noiseEnabled").GetBoolean()) {
        Near(Number(expected, "playerVolume"), levels.PlayerVolume, "disabled effects preserve player");
        Require(levels.PlayerFadeMilliseconds == 0, "disabled effects have no fade");
    } else {
        Require(levels.PlayerGain is >= 0 and <= 1 && levels.StereoWidth is >= 0 and <= 1, "bounded reception profile");
        if (levels.Deterioration >= .90) Require(levels.PlayerVolume == 0, "profile cutoff");
    }
    receptionOutputs.Add(new { id = Text(c, "id"), passed = true, stationProfileDiffersFromUpstream = true, levels });
}
Rejected("reception-nonfinite-q", () => ReceptionCalculator.Evaluate(double.NaN, 1, 1, 0.5));
Rejected("reception-negative-q", () => ReceptionCalculator.Evaluate(-1, 1, 1, 0.5));
Rejected("reception-invalid-volume", () => ReceptionCalculator.Evaluate(1, 2, 1, 0.5));
Rejected("reception-invalid-previous-volume", () => ReceptionCalculator.Evaluate(1, 1, double.NaN, 0.5));
Rejected("reception-invalid-random", () => ReceptionCalculator.Evaluate(1, 1, 1, 1));
Require(ReceptionCalculator.Evaluate(double.MaxValue, 0, 0, 0).NoiseVolume == 0, "silent finite overflow");
invariants.Add("finite-huge-q-at-zero-volume-remains-silent"); invariantCount++;

var output = new { passed = true, goldenCases = comparisons.Count, parityCases = parity, expectedDifferenceCases = expectedDifferences,
    invariantChecks = invariantCount, coordinateCandidateChecks = pointOutputs.Count, verifiedGameControlPoints = 0,
    automaticMapProfilesEnabled = 0, approximateProfileChecks = approximateProfileChecks.Count, receptionCases = receptionOutputs.Count,
    comparisons, invariants, coordinateCandidates = pointOutputs, approximateProfiles = approximateProfileChecks, receptionOutputs };
Directory.CreateDirectory(lab);
File.WriteAllText(Path.Combine(lab, "geography-results.json"), JsonSerializer.Serialize(output, jsonOptions) + "\n");
Console.WriteLine(JsonSerializer.Serialize(new { output.passed, output.goldenCases, output.parityCases, output.expectedDifferenceCases,
    output.invariantChecks, output.coordinateCandidateChecks, output.verifiedGameControlPoints, output.automaticMapProfilesEnabled,
    output.approximateProfileChecks, output.receptionCases }));

static string Text(JsonElement e, string key) => e.GetProperty(key).GetString() ?? throw new Exception("Null string: " + key);
static string? Maybe(JsonElement e, string key) => e.GetProperty(key).ValueKind == JsonValueKind.Null ? null : Text(e, key);
static double Number(JsonElement e, string key) => e.GetProperty(key).GetDouble();
static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
static void Near(double expected, double actual, string message)
{
    if (!double.IsFinite(expected) || !double.IsFinite(actual) || Math.Abs(expected - actual) > 1e-11 * Math.Max(1, Math.Abs(expected)))
        throw new Exception($"{message}: expected {expected:R}, got {actual:R}");
}
