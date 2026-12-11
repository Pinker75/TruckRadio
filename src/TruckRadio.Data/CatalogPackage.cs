using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TruckRadio.Application;
using TruckRadio.Domain;
using static TruckRadio.Data.JsonContract;

namespace TruckRadio.Data;

public sealed record StationEntry(string Id, string Name, string RegionId, string RegionName, string? Address, bool Playable,string? StreamId=null);
public sealed record CityArrayEntry(string Id, string Name, int Cities);

/// <summary>Frozen validated bytes. Never reopens a file after validation or evaluates source JavaScript.</summary>
public sealed partial class CatalogPackage
{
    private readonly JsonElement catalog;
    public string Snapshot { get; }
    public IReadOnlyList<StationEntry> Stations { get; }
    public IReadOnlyList<CityArrayEntry> Arrays { get; }
    private readonly IReadOnlyDictionary<string, string> streamKeys;
    private readonly TransmitRadioAddition? transmit;
    private readonly CountryCatalogs? countries;
    private readonly PreparedMap? prepared;
    public bool HasPreparedMap => prepared is not null;
    public bool HasCountries=>countries is not null;
    public CatalogPackage WithCountries(CountryCatalogs addition)=>new(catalog,Snapshot,transmit,addition);
    public bool HasTransmit=>transmit?.Enabled==true;
    public CatalogPackage WithTransmit(TransmitRadioAddition addition)=>new(catalog,Snapshot,addition);
    private CatalogPackage(JsonElement catalog, string snapshot,TransmitRadioAddition? transmit=null,CountryCatalogs? countries=null,PreparedMap? prepared=null)
    {
        this.catalog = catalog.Clone(); Snapshot = snapshot;this.transmit=transmit;this.countries=countries;this.prepared=prepared;
        var regions = Index(catalog, "regions"); var streams = Index(catalog, "streams");
        var links = catalog.GetProperty("regionStations").EnumerateArray().ToDictionary(r => S(r, "stationId"));
        Stations = Array.AsReadOnly(catalog.GetProperty("stations").EnumerateArray().Select(s => {
            var rid = S(links[S(s, "id")], "regionId");
            var candidate = s.GetProperty("streamIds").EnumerateArray().Select(id => streams[id.GetString()!]).FirstOrDefault(s => S(s, "status") == "candidate");
            var url = candidate.ValueKind == JsonValueKind.Undefined ? null : S(candidate, "normalizedUrl");
            return new StationEntry(S(s, "id"), S(s, "name"), RuntimeRegion(rid), S(regions[rid], "name"), url,
                S(s, "kind") == "station" && s.GetProperty("playableCandidate").GetBoolean(),candidate.ValueKind==JsonValueKind.Undefined?null:S(candidate,"id"));
        }).ToArray());
        if(HasTransmit)Stations=Array.AsReadOnly(Stations.Append(transmit!.Station).ToArray());
        if(countries is not null)Stations=Array.AsReadOnly(Stations.Where(s=>!countries.Stations.Any(n=>n.Id==s.Id)).Concat(countries.Stations).ToArray());
        if(prepared is not null) {
            var existing = Stations.ToDictionary(s => s.Id, StringComparer.Ordinal);
            var active = prepared.Stations.Select(s => existing.TryGetValue(s.Id, out var old) && old.Address == s.Address
                ? s with { StreamId = old.StreamId } : s);
            var preparedIds = prepared.Stations.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            Stations = Array.AsReadOnly(active.Concat(Stations.Where(s => !preparedIds.Contains(s.Id))).ToArray());
        }
        Arrays = Array.AsReadOnly(catalog.GetProperty("cityArrays").EnumerateArray()
            .Select(a => new CityArrayEntry(S(a, "id"), S(a, "variable"), a.GetProperty("cityIds").GetArrayLength())).ToArray());
        streamKeys = new ReadOnlyDictionary<string, string>(Stations.ToDictionary(s => s.Id,
            s => s.Address is null ? s.Id : Hash(Encoding.UTF8.GetBytes(s.Address))));
        if(countries is not null)Stations=Array.AsReadOnly(Stations.Where(s=>!countries.ExcludesStations(s.RegionId)).ToArray());
    }
    public RadioMap CreateMap(string profile, IReadOnlyList<string> arrays, IReadOnlyDictionary<string, string>? favorites = null,bool includeLocal=true)
    {
        if (includeLocal && prepared is not null && profile == PreparedMap.Selection)
            return new(profile, prepared.Cities, prepared.Regions, prepared.Candidates, streamKeys, favorites, silenceOutsideCoverage: true);
        // Empty explicit selection is Manual-only. Auto becomes available only after a valid nonempty projection.
        if (arrays.Count > 0) {
            var map=RadioMap.FromPreparedProjection(CatalogProjection.ReadForApproximateAuto(catalog, profile, arrays), streamKeys, favorites);
            if(includeLocal)map=transmit?.Apply(map,true)??map;
            return includeLocal?countries?.Apply(map)??map:map;
        }
        Require(CatalogProjection.ConfiguredProfileStatus(catalog, profile) == "available-approximate-auto");
        var manualRegions=catalog.GetProperty("regions").EnumerateArray()
            .Select(r => new CoverageRegion(S(r, "id"), r.GetProperty("relativeRadius").GetDouble()))
            .Concat(countries?.AddedRegions??[]);
        var knownRegions = manualRegions.ToArray();
        var regionIds = knownRegions.Select(r => RuntimeRegion(r.Id)).ToHashSet(StringComparer.Ordinal);
        var empty=new RadioMap(profile, [], knownRegions,
            Stations.Where(s=>s.Id!=TransmitRadioAddition.StationId&&(prepared is null||regionIds.Contains(s.RegionId)))
                .Select(s => new RadioCandidate(s.Id, s.RegionId, s.Playable)), streamKeys, favorites);
        return includeLocal?transmit?.Apply(empty,false)??empty:empty;
    }
    public static CatalogPackage Load(string directory)
    {
        try {
            var pointer = Parse(ReadBounded(Path.Combine(directory, "current.json"), 4096));
            Require(pointer.EnumerateObject().Select(p => p.Name).ToHashSet().SetEquals(["schemaVersion", "snapshot"]) && pointer.GetProperty("schemaVersion").GetInt32() == 1);
            string snapshot = S(pointer, "snapshot"); Require(IsHash(snapshot));
            string folder = Path.Combine(directory, "snapshots", snapshot);
            var manifest = Parse(ReadBounded(Path.Combine(folder, "manifest.json"), 4096));
            Require(manifest.EnumerateObject().Select(p => p.Name).ToHashSet().SetEquals(["schemaVersion", "sha256"]) && manifest.GetProperty("schemaVersion").GetInt32() == 1);
            var hashes = manifest.GetProperty("sha256");
            Require(hashes.EnumerateObject().Select(p => p.Name).ToHashSet().SetEquals(["catalog.json", "identity-ledger.json", "import-report.json"]));
            Require(Hash(Canonical(hashes)) == snapshot);
            var frozen = new Dictionary<string, JsonElement>();
            foreach (var property in hashes.EnumerateObject()) {
                string hash = property.Value.GetString()!; Require(IsHash(hash));
                byte[] bytes = ReadBounded(Path.Combine(folder, property.Name), 64 * 1024 * 1024);
                Require(Hash(bytes) == hash); frozen.Add(property.Name, Parse(bytes));
            }
            var catalog = frozen["catalog.json"]; var ledger = frozen["identity-ledger.json"];
            foreach (var (value, name) in new[] { (catalog, "catalog"), (ledger, "identity-ledger") }) {
                using var resource = typeof(CatalogPackage).Assembly.GetManifestResourceStream(name + ".schema.json")!;
                using var schema = JsonDocument.Parse(resource); Validate(value, schema.RootElement, schema.RootElement);
            }
            ValidateLinks(catalog, ledger);
            var report = frozen["import-report.json"]; Require(report.GetProperty("schemaVersion").GetInt32() == 1);
            return new(catalog, snapshot);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException or OverflowException or FormatException) {
            // No paths, raw data, network URLs or credentials in user-visible diagnostics.
            throw new InvalidDataException("Каталог не найден, повреждён или несовместим. Проверьте локальный пакет данных.");
        }
    }
    private static void ValidateLinks(JsonElement c, JsonElement ledger)
    {
        var regions = Index(c, "regions"); var stations = Index(c, "stations"); var streams = Index(c, "streams");
        var cities = Index(c, "cities"); var arrays = Index(c, "cityArrays"); var profiles = Index(c, "mapProfiles");
        var records = ledger.GetProperty("records").EnumerateArray().ToArray();
        Require(records.Select(r => S(r, "stationId")).Distinct().Count() == records.Length);
        var active = records.Where(r => r.GetProperty("active").GetBoolean()).ToDictionary(r => S(r, "stationId"));
        Require(active.Keys.ToHashSet().SetEquals(stations.Keys) && active.Values.Select(r => S(r, "locator")).Distinct().Count() == active.Count);
        foreach (var s in stations.Values) {
            var ids = s.GetProperty("streamIds").EnumerateArray().Select(i => i.GetString()!).ToArray();
            Require(ids.Distinct().Count() == ids.Length && ids.All(id => streams.ContainsKey(id) && S(streams[id], "stationId") == S(s, "id")));
            bool playable = s.GetProperty("playableCandidate").GetBoolean();
            Require(playable == ids.Any(id => S(streams[id], "status") == "candidate"));
            if (S(s, "kind") != "station") Require(!playable);
            if (S(s, "kind") == "separator") Require(ids.Length == 0);
            var r = active[S(s, "id")]; var provenance = s.GetProperty("provenance");
            Require(Equal(provenance.GetProperty("raw"), r.GetProperty("raw")) && S(provenance, "locator") == S(r, "locator"));
            var fingerprint = Parse(Encoding.UTF8.GetBytes("{\"raw\":" + r.GetProperty("raw").GetRawText() + ",\"region\":" + JsonSerializer.Serialize(S(r, "region")) + "}"));
            Require(Hash(Canonical(fingerprint)) == S(r, "fingerprint"));
        }
        foreach (var stream in streams.Values) {
            var id = S(stream, "stationId"); Require(stations.ContainsKey(id) && stations[id].GetProperty("streamIds").EnumerateArray().Any(v => v.GetString() == S(stream, "id")));
            Require(S(stream, "originalUrl") == active[id].GetProperty("raw").GetProperty("url").GetString());
            if (S(stream, "status") == "candidate") {
                var url = S(stream, "normalizedUrl"); Require(url == S(stream, "originalUrl").Trim() && ValidUrl(url));
            } else Require(stream.GetProperty("normalizedUrl").ValueKind == JsonValueKind.Null);
        }
        var pairs = new HashSet<(string, int)>(); var memberships = new HashSet<string>();
        foreach (var link in c.GetProperty("regionStations").EnumerateArray()) {
            string region = S(link, "regionId"), id = S(link, "stationId"); int order = link.GetProperty("order").GetInt32();
            Require(regions.ContainsKey(region) && stations.ContainsKey(id) && pairs.Add((region, order)) && memberships.Add(id));
            Require(region == "ets2:region:" + S(active[id], "region") && S(active[id], "locator") == "stations/" + S(active[id], "region") + "/" + order);
        }
        Require(memberships.SetEquals(stations.Keys));
        foreach (var group in pairs.GroupBy(p => p.Item1)) Require(group.Select(p => p.Item2).Order().SequenceEqual(Enumerable.Range(0, group.Count())));
        foreach (var city in cities.Values) {
            string aid = S(city, "arrayId"); Require(regions.ContainsKey(S(city, "regionId")) && arrays.ContainsKey(aid) && arrays[aid].GetProperty("cityIds").EnumerateArray().Any(id => id.GetString() == S(city, "id")));
        }
        foreach (var a in arrays.Values) {
            var ids = a.GetProperty("cityIds").EnumerateArray().Select(i => i.GetString()!).ToArray();
            Require(ids.Distinct().Count() == ids.Length && ids.All(id => cities.ContainsKey(id) && S(cities[id], "arrayId") == S(a, "id")));
        }
        var orderIds = c.GetProperty("originalMergeOrder").EnumerateArray().Select(i => i.GetString()!).ToArray();
        Require(orderIds.Length > 0 && orderIds.Distinct().Count() == orderIds.Length && orderIds.All(arrays.ContainsKey));
        Require(orderIds.Sum(id => arrays[id].GetProperty("cityIds").GetArrayLength()) == c.GetProperty("originalMergedCityCount").GetInt32());
        foreach (var a in arrays.Values) Require(a.GetProperty("activeInOriginal").GetBoolean() == orderIds.Contains(S(a, "id")));
        foreach (var p in profiles.Values) Require(!p.GetProperty("enabled").GetBoolean() && S(p, "verification") == "unverified" && p.GetProperty("candidateArrayIds").EnumerateArray().All(a => arrays.ContainsKey(a.GetString()!)));
        var dispositions = c.GetProperty("dispositions").EnumerateArray().ToArray();
        Require(dispositions.Length == stations.Count && dispositions.Select(d => S(d, "stationId")).ToHashSet().SetEquals(stations.Keys) && dispositions.Select(d => S(d, "locator")).Distinct().Count() == dispositions.Length);
        foreach (var d in dispositions) {
            var s = stations[S(d, "stationId")];
            Require(S(d, "locator") == S(s.GetProperty("provenance"), "locator") && S(d, "result") == (S(s, "kind") switch { "station" => "imported", "separator" => "separator", _ => "rejected" }));
        }
    }
    // Transport validates DNS and every redirect/segment before any connection. This is syntax only.
    private static bool ValidUrl(string value) => !value.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch) || ch == '\\') &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && uri.Port is > 0 and <= 65535;
    private static Dictionary<string, JsonElement> Index(JsonElement c, string key) => c.GetProperty(key).EnumerateArray().ToDictionary(r => S(r, "id"), StringComparer.Ordinal);
    private static string S(JsonElement e, string key) => e.GetProperty(key).GetString() ?? throw new InvalidDataException("Null string");
    private static string RuntimeRegion(string id) => id == "ets2:region:global" ? "global" : id;
    private static bool IsHash(string v) => v.Length == 64 && v.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static byte[] ReadBounded(string path, int maximum)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(stream.Length <= maximum); using var memory = new MemoryStream();
        var buffer = new byte[32768]; int n;
        while ((n = stream.Read(buffer)) != 0) { Require(memory.Length + n <= maximum); memory.Write(buffer, 0, n); }
        return memory.ToArray();
    }
    private static JsonElement Parse(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 64 });
        UniqueProperties(document.RootElement); return document.RootElement.Clone();
    }
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    // Matches Python encoded() for schema-v1 source JSON, retaining original numeric tokens.
    private static byte[] Canonical(JsonElement value)
    {
        var options = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var b = new StringBuilder();
        void Write(JsonElement v, int depth) {
            string pad = new(' ', depth * 2), childPad = pad + "  ";
            if (v.ValueKind == JsonValueKind.Object) {
                var properties = v.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).ToArray(); b.Append('{');
                for (int i = 0; i < properties.Length; i++) { b.Append(i == 0 ? "\n" : ",\n").Append(childPad).Append(JsonSerializer.Serialize(properties[i].Name, options)).Append(": "); Write(properties[i].Value, depth + 1); }
                if (properties.Length > 0) b.Append('\n').Append(pad); b.Append('}');
            } else if (v.ValueKind == JsonValueKind.Array) {
                var items = v.EnumerateArray().ToArray(); b.Append('[');
                for (int i = 0; i < items.Length; i++) { b.Append(i == 0 ? "\n" : ",\n").Append(childPad); Write(items[i], depth + 1); }
                if (items.Length > 0) b.Append('\n').Append(pad); b.Append(']');
            } else if (v.ValueKind == JsonValueKind.String) b.Append(JsonSerializer.Serialize(v.GetString(), options));
            else b.Append(v.GetRawText());
        }
        Write(value, 0); b.Append('\n'); return Encoding.UTF8.GetBytes(b.ToString());
    }
}
