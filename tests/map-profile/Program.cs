using System.Text.Json;
using TruckRadio.Application;
using TruckRadio.Data;
using TruckRadio.Desktop;
using TruckRadio.Domain;

var workspace = Path.GetFullPath(args[0]);
var packageRoot = Path.GetFullPath(args[1]);
if (!packageRoot.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("Supply a disposable package staging directory under TEMP");
var original = CatalogPackage.Load(Path.Combine(workspace, "data/catalogs/ets2"));
var prepared = CatalogPackage.AttachPreparedMapIfPresent(packageRoot, original);
const string selection = "ets2:profile:quper-260";
const string denmark = "ets2:region:denmark";
const string dr = "station:303d7ec2-4c90-5253-be19-0dadd24ca54f";
var map = prepared.CreateMap(selection, [], new Dictionary<string, string> { [denmark] = dr });
var oldPreset = GeographyPreset.Load(Path.Combine(workspace, GeographyPreset.RelativePath), original);
var oldCountries = CountryCatalogs.Load(Path.Combine(workspace, "data/country-catalog"), original);
var legacyMap = original.WithCountries(oldCountries).CreateMap(selection, oldPreset.ArrayIds);
var shatsk = new WorldPosition(102317.96105146408, -36297.52021443844);
static HashSet<string> Available(RadioMap m, WorldPosition at, string region) =>
    CoverageCalculator.Evaluate(at, m.Cities, m.Regions, m.Stations).AvailableStations
        .Where(s => s.RegionId == region).Select(s => s.Id).ToHashSet();
var elets = map.Cities.Single(c => c.GameName == "elec_pr");
var livny = map.Cities.Single(c => c.GameName == "livny_pr");
const string eletsFeed = "station:b739e535-0205-59a7-a500-c89f138ab1c1";
const string livnyFeed = "station:a8d09173-407e-5f03-b947-2be09e93df9a";
var network = map.Stations.Single(s => s.Id == eletsFeed).Network;
Require(network is not null && map.Stations.Single(s => s.Id == livnyFeed).Network == network, "two branches of the same network");
var upstream = original.Stations.Select(s => s.Id).ToHashSet();
Require(map.Stations.Where(s => upstream.Contains(s.Id)).All(s => s.Network is null), "Local Radio IDs never grouped");
Require(map.ExpandNetworkFavorites(new HashSet<string>{eletsFeed}).Contains(livnyFeed), "old favorite follows network");
CoverageResult At(CoverageCity city, string? playing = null) =>
    CoverageCalculator.Evaluate(new(city.X, city.Z), map.Cities, map.Regions, map.Stations, currentStationId: playing);
foreach (var (city, feed) in new[]{(elets,eletsFeed),(livny,livnyFeed)}) {
    var result = At(city);
    Require(result.AvailableStations.Single(s => s.Network == network).Id == feed, "strongest local feed on first tune: " + city.GameName);
    Require(result.AvailableStations.Count(s => s.Network == "ТОП-РАДИО") == 1, "one Top radio row");
}
Require(At(livny,eletsFeed).AvailableStations.Single(s => s.Network == network).Id == eletsFeed, "keep playing feed on full-strength tie");
var belgorod = map.Cities.Single(c => c.GameName == "belcity" && c.RegionId == elets.RegionId);
Require(At(belgorod).AvailableStations.Count(s => s.Network == "Z") == 1, "Belgorod has one Z row");
var follow = new RadioCoordinator(map, _ => 0);
follow.Dispatch(0,new SelectManual(eletsFeed));
follow.Dispatch(1,new AudioFeedback(follow.State.Generation,AudioFeedbackKind.Playing));
follow.Dispatch(2,new SetAuto());
void Drive(long seq, double x, double z) => follow.Dispatch(seq*100,new Frames([new("ets2","1.62.3.3",1,"network","test",seq,seq*100,true,false,true,x,z)]));
Drive(1,elets.X,elets.Z);
Drive(2,livny.X,livny.Z);
Require(follow.State.StationId == eletsFeed, "no retune on tie");
Drive(3,livny.X+(livny.X-elets.X)*.7,livny.Z+(livny.Z-elets.Z)*.7);
Require(follow.State.StationId == livnyFeed, "Auto follows the stronger branch of current network");
Drive(4,900000,900000);
Require(follow.State.StationId is null, "network disappears outside its coverage");
Console.WriteLine("PASS network overlap, strongest branch, tie, favorite, exit and upstream isolation");
var expectedRussian = Available(legacyMap, shatsk, "ets2:region:russia");
Require(expectedRussian.Count == 58 && expectedRussian.SetEquals(Available(map, shatsk, "ets2:region:russia")), "exact legacy 58 IDs at Shatsk");
var atShatsk = new RadioCoordinator(map, _ => 0);
atShatsk.Dispatch(0, new SetAuto());
atShatsk.Dispatch(100, new Play());
atShatsk.Dispatch(200, new Frames([new("ets2", "1.62.3.3", 1, "shatsk", "test", 1, 200, true, false, true, shatsk.X, shatsk.Z)]));
Require(atShatsk.State.StationId is {} selected && expectedRussian.Contains(selected), "Auto at Shatsk selects from the legacy set");
var kamchatka = map.Stations.Single(s => s.Id == "station:b490ab8f-69e6-5948-89a0-2cb267cad4f7");
Require(kamchatka.CityIds is { Count: 0 }, "local feed without emitting centers cannot use national coverage");
var perm = map.Cities.Single(c => c.GameName == "oktaybr_rfex");
Require(Available(map, new(perm.X, perm.Z), perm.RegionId).Contains("station:ea915dd8-ebcc-5fff-8f0b-59cdf7fd99b6"), "Privet available at its own center");
Require(map.Stations.Single(s => s.Id == dr).CityIds is null, "DR P1 retains its explicit regional assignment");
Console.WriteLine("PASS Shatsk exact 58 IDs, local scope, missing center and regional scope");
Require(prepared.HasPreparedMap && map.SilenceOutsideCoverage && map.Cities.Count == 3020 && map.Stations.Count == 2651, "approved profile loaded");
Require(prepared.Stations.Single(s => s.Id == dr) is { Playable: true, StreamId: null, Address: "https://drliveradio2.akamaized.net/hls/live/2118698/p1/masterab.m3u8" }, "DR retains ID and uses new address without old decoder hint");
Require(map.Stations.Single(s => s.Id == dr).RelativeRadius is null, "normalized legacy radius does not create a new station limit");
foreach (string name in new[] { "Antena 1 São Paulo", "Radio Uruguay 1050", "Radio 7 Neuquén" })
    Require(!map.Stations.Single(s => s.Id == prepared.Stations.Single(s => s.Name == name).Id).Playable, "unconfirmed stream held: " + name);
Require(prepared.CreateMap("ets2:profile:dlc", []).Cities.Count == 0, "legacy Manual selection");
Require(!original.CreateMap(selection, []).SilenceOutsideCoverage, "rollback selects legacy path");

var settingsRoot = Path.Combine(packageRoot, "settings-check");
var settings = new DesktopSettingsStore(settingsRoot);
var favorites = new FavoriteStationsStore(settingsRoot);
settings.Save(new(1, .2, SelectionMode.Auto, new() { [denmark] = dr }));
favorites.Save([dr]);
var restored = settings.Load().Value;
var preferred = favorites.Load(restored.Favorites.Values).Ids;
var player = new RadioCoordinator(map, _ => 0);
long seq = 0, time = 0;
void Send(RadioEvent command) => player.Dispatch(time += 250, command);
void Position(double x, double z) => Send(new Frames([new("ets2", "1.62.3.3", 1, "other-ets2-mod-set", "test", ++seq, time + 250, true, false, true, x, z)]));

Send(new SetFavorites(restored.Favorites, preferred));
Send(new SetAuto());
Send(new Play());
Position(900000, 900000);
Require(player.State is { PlayRequested: true, Playback: PlaybackState.NoStation, StationId: null }
    && !player.DrainActions().Any(a => a.Kind == AudioActionKind.Play), "Auto starts silent outside stations");
var aalborg = map.Cities.Single(c => c.GameName == "aalborg" && c.RegionId == denmark);
Position(aalborg.X, aalborg.Z);
Require(player.State.StationId == dr && player.DrainActions().Any(a => a.Kind == AudioActionKind.Play && a.StationId == dr), "existing favorite selected at our city coordinates on other mod set");
Send(new AudioFeedback(player.State.Generation, AudioFeedbackKind.Playing));
player.DrainActions();
Position(aalborg.X - 3500, aalborg.Z);
Require(player.State is { Playback: PlaybackState.Playing, Q: > 0 }, "signal attenuates inside coverage: " + player.State);
var oldGeneration = player.State.Generation;
Position(900000, 900000);
Require(player.State is { PlayRequested: true, Playback: PlaybackState.NoStation, StationId: null, Q: null }
    && player.DrainActions().Any(a => a.Kind == AudioActionKind.Cancel && a.Generation == oldGeneration), "leaving all coverage cancels audio without switching Auto off");
Send(new Tick());
Send(new AudioFeedback(oldGeneration, AudioFeedbackKind.Playing));
Require(!player.DrainActions().Any(a => a.Kind == AudioActionKind.Play) && player.State.Playback == PlaybackState.NoStation, "old feedback and retry cannot restart outside coverage");
Position(aalborg.X, aalborg.Z);
Require(player.State.StationId == dr && player.DrainActions().Any(a => a.Kind == AudioActionKind.Play && a.Generation > oldGeneration), "re-entering coverage resumes the favorite");

var keflavik = map.Cities.Single(c => c.RegionId == "ets2:region:iceland" && c.GameName == "keflavik");
Require(keflavik.RelativeRadius == .7 && CoverageCalculator.Evaluate(new(keflavik.X, keflavik.Z), map.Cities, map.Regions, map.Stations)
    .AvailableStations.Any(s => s.RegionId == keflavik.RegionId), "Iceland emits at approved Keflavík position");
var snapshotRoot = Path.Combine(packageRoot, "data/map-profiles");
var pointerPath = Path.Combine(snapshotRoot, "current.json");
using var pointer = JsonDocument.Parse(File.ReadAllBytes(pointerPath));
var root = Path.Combine(snapshotRoot, "snapshots", pointer.RootElement.GetProperty("snapshot").GetString()!);
using var cities = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "cities.json")));
using var profile = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "profile.json")));
Require(profile.RootElement.GetProperty("id").GetString() == "prepared:mega-map-0.2", "Mega Map 0.2 loaded");
var newPlace = profile.RootElement.GetProperty("placements").EnumerateArray().Single(p => p.GetProperty("gameToken").GetString() == "kirkjubaejar");
var newPosition = newPlace.GetProperty("position");
var atNewPlace = CoverageCalculator.Evaluate(new(newPosition.GetProperty("x").GetDouble(), newPosition.GetProperty("z").GetDouble()), map.Cities, map.Regions, map.Stations);
Require(map.Cities.All(c => c.GameName != "kirkjubaejar"), "small settlement does not emit");
Require(!atNewPlace.AvailableStations.Any(), "no station reaches the new Icelandic settlement");
var originalScopes = new Dictionary<(string Region, string City), HashSet<string>>();
foreach (var file in Directory.GetFiles(Path.Combine(workspace, "data/country-catalog"), "*.json")) {
    using var country = JsonDocument.Parse(File.ReadAllBytes(file));
    foreach (var city in country.RootElement.GetProperty("cities").EnumerateArray()) {
        if (!city.TryGetProperty("stationIds", out var ids) || ids.ValueKind == JsonValueKind.Null) continue;
        originalScopes.Add((city.GetProperty("regionId").GetString()!, city.GetProperty("id").GetString()!),
            ids.EnumerateArray().Select(id => id.GetString()!).ToHashSet());
    }
}
var activeBindings = map.Cities.Select(c => c.Id).ToHashSet();
var scopedStations = map.Stations.Where(s => s.CityIds is not null)
    .SelectMany(s => s.CityIds!.Select(city => (City: city, Station: s.Id))).ToLookup(x => x.City, x => x.Station);
var oldStations = originalScopes.Values.SelectMany(ids => ids).ToHashSet();
foreach (var binding in profile.RootElement.GetProperty("radioBindings").EnumerateArray()) {
    var legacyId = binding.GetProperty("legacyCityId").GetString();
    if (legacyId is null || !originalScopes.TryGetValue((binding.GetProperty("regionId").GetString()!, legacyId), out var oldIds)) continue;
    var id = binding.GetProperty("id").GetString()!;
    var stored = binding.GetProperty("stationIds").EnumerateArray().Select(s => s.GetString()!);
    Require(oldIds.SetEquals(stored), "legacy station IDs differ in profile: " + id);
    var actual = scopedStations[id].Where(oldStations.Contains);
    Require(activeBindings.Contains(id) ? oldIds.SetEquals(actual) : !actual.Any(), "legacy runtime scope differs: " + id);
}
Console.WriteLine("PASS all available country sources matched by legacy ID, including non-emitting bindings");
var cityIds = cities.RootElement.GetProperty("cities").EnumerateArray().Select(c => c.GetProperty("id").GetString()).ToHashSet();
var placed = profile.RootElement.GetProperty("placements").EnumerateArray().Select(p => p.GetProperty("cityId").GetString()).ToHashSet();
var withheld = profile.RootElement.GetProperty("excludedCities").EnumerateArray().Select(x => x.GetProperty("cityId").GetString()).ToArray();
Require(cityIds.Count == 4119 && placed.Count == 3442 && withheld.Length == 658 && withheld.All(id => cityIds.Contains(id) && !placed.Contains(id)), "omitted localizations retain unique canonical IDs");

using var labels = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(workspace,
    "lab/map-revision/20261206/recovery-scan-v2/reconciliation/map-labels.json")));
using var comparison = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(workspace,
    "lab/map-revision/20261210/step-6-review/coverage-by-map-node.json")));
var expected = comparison.RootElement.EnumerateArray().ToDictionary(row => row.GetProperty("uid").GetString()!,
    row => row.GetProperty("draft").GetProperty("regions").EnumerateArray().Select(region => region.GetString()).ToHashSet());
int covered = 0;
foreach (var label in labels.RootElement.EnumerateArray()) {
    var uid = label.GetProperty("uid").GetString()!;
    var position = new WorldPosition(label.GetProperty("x").GetDouble(), label.GetProperty("z").GetDouble());
    var regions = CoverageCalculator.Evaluate(position, map.Cities, map.Regions, []).Regions
        .Where(r => r.IsWithinCoverage).Select(r => r.RegionId).ToArray();
    Require(expected[uid].SetEquals(regions), "coverage differs at " + uid);
    if (regions.Length > 0) covered++;
}
Require(expected.Count == 3466 && covered == 3242, "covered current map points");

// The supplied staging directory is disposable. Corrupt only its copy.
var path = Path.Combine(root, "profile-assignments.json");
var bytes = File.ReadAllBytes(path);
try {
    File.AppendAllText(path, " ");
    bool rejected = false;
    try { CatalogPackage.AttachPreparedMapIfPresent(packageRoot, original); }
    catch (InvalidDataException) { rejected = true; }
    Require(rejected, "corrupt snapshot rejected");
} finally {
    File.WriteAllBytes(path, bytes);
}
Console.WriteLine("PASS approved map, station scope, favorites, stop/resume Auto, Iceland, legacy fallback, omitted cities and corruption rejection");
Console.WriteLine($"PASS static coverage at {expected.Count} points ({covered} covered)");

static void Require(bool condition, string description)
{
    if (!condition) throw new Exception(description);
}
