using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TruckRadio.Application;
using TruckRadio.Domain;

namespace TruckRadio.Data;

/// <summary>Validated country files; a new city never requires a code whitelist.</summary>
public sealed class CountryCatalogs
{
    public const string RelativePath="data/countries";
    public static CatalogPackage AttachIfPresent(string root,CatalogPackage package)
        =>Directory.Exists(Path.Combine(root,RelativePath))?package.WithCountries(Load(Path.Combine(root,RelativePath),package)):package;
    private sealed record City(string Operation,CoverageCity Value,string[]? StationIds);
    private readonly List<City> cities=[];
    private readonly List<CoverageRegion> regions=[];
    private readonly HashSet<string> replacedStationRegions=[];
    private readonly HashSet<string> excludedStationRegions=[];
    internal IReadOnlyList<CoverageRegion> AddedRegions => regions;
    internal bool ExcludesStations(string regionId) => excludedStationRegions.Contains(regionId);
    private Dictionary<string,bool> playable=[];
    public IReadOnlyList<StationEntry> Stations {get;private set;}=[];
    public static CountryCatalogs Load(string directory,CatalogPackage package)
    {
        var result=new CountryCatalogs();
        var original=package.CreateMap("ets2:profile:quper-260",package.Arrays.Select(a=>a.Id).ToArray());
        var knownCities=original.Cities.ToDictionary(c=>c.Id);
        var knownRegions=original.Regions.ToDictionary(r=>r.Id);
        var knownStations=package.Stations.ToDictionary(s=>s.Id);
        var additions=new List<StationEntry>();
        var touched=new HashSet<string>();var touchedStations=new HashSet<string>();var countries=new HashSet<string>();
        var files=Directory.GetFiles(directory,"*.json").Order(StringComparer.Ordinal).ToArray();
        if(files.Length==0)throw new InvalidDataException("Нет файлов стран в data/countries.");
        foreach(var path in files) {
            string record="заголовок";
            try {
                using var stream=File.OpenRead(path);
                JsonContract.Require(stream.Length is >0 and <=16777216);
                using var doc=JsonDocument.Parse(stream,new JsonDocumentOptions{MaxDepth=16});
                var root=doc.RootElement;JsonContract.UniqueProperties(root);
                JsonContract.Require(root.GetProperty("schemaVersion").GetInt32()==1&&root.GetProperty("snapshot").GetString()==package.Snapshot&&root.GetProperty("profileId").GetString()==original.ProfileId);
                string country=Text(root,"country");JsonContract.Require(countries.Add(country));
                foreach(var row in root.GetProperty("regions").EnumerateArray()) {
                    record=Text(row,"id");double radius=row.GetProperty("relativeRadius").GetDouble();
                    JsonContract.Require(double.IsFinite(radius)&&radius>0);
                    if(knownRegions.TryGetValue(record,out var existing))JsonContract.Require(existing.RelativeRadius==radius);
                    else {var region=new CoverageRegion(record,radius);knownRegions.Add(record,region);result.regions.Add(region);}
                }
                foreach(var id in root.GetProperty("replaceStationRegions").EnumerateArray()) {
                    record=id.GetString()!;JsonContract.Require(knownRegions.ContainsKey(record)&&result.replacedStationRegions.Add(record));
                }
                if(root.TryGetProperty("excludeStationRegions",out var excluded)) {
                    foreach(var id in excluded.EnumerateArray()) {
                        record=id.GetString()!;JsonContract.Require(knownRegions.ContainsKey(record)&&result.excludedStationRegions.Add(record));
                    }
                }
                foreach(var row in root.GetProperty("stations").EnumerateArray()) {
                    record=Text(row,"id");string region=Text(row,"regionId");string? url=row.GetProperty("url").GetString();
                    JsonContract.Require(knownRegions.ContainsKey(region)&&(url is null||Uri.TryCreate(url,UriKind.Absolute,out var uri)&&uri.Scheme is "http" or "https"&&uri.UserInfo.Length==0&&uri.Fragment.Length==0&&!url.Any(char.IsWhiteSpace)));
                    JsonContract.Require(touchedStations.Add(record));
                    string operation=Text(row,"operation");knownStations.TryGetValue(record,out var existing);
                    JsonContract.Require(operation=="update"?existing is not null&&existing.RegionId==region:operation=="add"&&existing is null);
                    var station=new StationEntry(record,Text(row,"name"),region,Text(row,"regionName"),url,url is not null,existing is not null&&existing.Address==url?existing.StreamId:null);
                    knownStations[record]=station;additions.Add(station);
                }
                foreach(var row in root.GetProperty("cities").EnumerateArray()) {
                    record=Text(row,"id");string operation=Text(row,"operation"),region=Text(row,"regionId");
                    JsonContract.Require(touched.Add(record)&&knownRegions.ContainsKey(region));
                    JsonContract.Require(operation=="update"?knownCities.ContainsKey(record)&&knownCities[record].RegionId==region:operation=="add"&&!knownCities.ContainsKey(record));
                    var population=row.GetProperty("population");
                    JsonContract.Require(population.ValueKind==JsonValueKind.Null||(population.TryGetInt64(out long n)&&n>=0));
                    bool specialObject=row.GetProperty("specialObject").GetBoolean();
                    bool hasBound=row.TryGetProperty("populationUpperBound",out var upperBound);
                    if(hasBound)JsonContract.Require(population.ValueKind==JsonValueKind.Null&&!specialObject&&
                        upperBound.TryGetInt64(out long bound)&&bound is >=0 and <5000);
                    double radius=specialObject||hasBound?0:PopulationRadius.CityMultiplier(population.ValueKind==JsonValueKind.Null?null:population.GetInt64());
                    if(row.TryGetProperty("preserveOriginalRadius",out var hold)&&hold.GetBoolean()) {
                        JsonContract.Require(operation=="update"&&population.ValueKind==JsonValueKind.Null&&!specialObject&&!hasBound);
                        radius=knownCities[record].RelativeRadius;
                    }
                    double x=row.GetProperty("x").GetDouble(),z=row.GetProperty("z").GetDouble(),noise=row.GetProperty("relativeWhitenoise").GetDouble();
                    JsonContract.Require(double.IsFinite(x)&&double.IsFinite(z)&&double.IsFinite(noise)&&noise>0);
                    string[]? ids=row.GetProperty("stationIds").ValueKind==JsonValueKind.Null?null:row.GetProperty("stationIds").EnumerateArray().Select(v=>v.GetString()!).ToArray();
                    JsonContract.Require(ids is null||ids.Distinct().Count()==ids.Length&&ids.All(id=>knownStations.TryGetValue(id,out var s)&&s.RegionId==region));
                    result.cities.Add(new(operation,new(record,Text(row,"gameName"),region,x,z,radius,noise),ids));
                }
            } catch(Exception error) when(error is IOException or JsonException or InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException or OverflowException) {
                throw new InvalidDataException($"Файл страны {Path.GetFileName(path)}, запись {record}: неверные или несовместимые данные.",error);
            }
        }
        if(result.excludedStationRegions.Overlaps(result.replacedStationRegions)||
            additions.Any(s=>result.ExcludesStations(s.RegionId))||
            result.cities.Any(c=>c.StationIds is {Length:>0}&&result.ExcludesStations(c.Value.RegionId)))
            throw new InvalidDataException("В исключённых радиорегионах нельзя назначать станции.");
        result.Stations=additions.AsReadOnly();
        result.playable=knownStations.ToDictionary(p=>p.Key,p=>p.Value.Playable);
        _=result.Apply(original);
        return result;
    }
    public RadioMap Apply(RadioMap original)
    {
        if(original.ProfileId!="ets2:profile:quper-260")return original;
        var updates=cities.Where(c=>c.Operation=="update").ToDictionary(c=>c.Value.Id);
        var next=original.Cities.Select(c=>updates.TryGetValue(c.Id,out var update)?update.Value:c)
            .Concat(cities.Where(c=>c.Operation=="add").Select(c=>c.Value)).Where(c=>c.RelativeRadius>0).ToArray();
        var stationUpdates=Stations.ToDictionary(s=>s.Id);
        var candidates=original.Stations.Where(s=>!replacedStationRegions.Contains(s.RegionId)&&!ExcludesStations(s.RegionId))
            .Select(s=>stationUpdates.TryGetValue(s.Id,out var update)?s with{Playable=update.Playable}:s).ToDictionary(s=>s.Id);
        var ids=next.Select(c=>c.Id).ToHashSet();
        foreach(var group in cities.Where(c=>ids.Contains(c.Value.Id)&&c.StationIds is not null).SelectMany(c=>c.StationIds!.Select(id=>(Id:id,City:c.Value))).GroupBy(p=>p.Id)) {
            var first=group.First();
            candidates[first.Id]=new(first.Id,first.City.RegionId,playable[first.Id],null,group.Select(p=>p.City.Id).ToArray());
        }
        var keys=original.StreamKeys.ToDictionary(p=>p.Key,p=>p.Value);
        foreach(var s in Stations)keys[s.Id]=s.Address is null?s.Id:Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s.Address)));
        return new(original.ProfileId,next,original.Regions.Concat(regions),candidates.Values,keys,original.Favorites);
    }
    private static string Text(JsonElement row,string key)
    {
        string? value=row.GetProperty(key).GetString();JsonContract.Require(!string.IsNullOrWhiteSpace(value));return value!;
    }
}
