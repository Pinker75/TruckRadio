using System.Collections.ObjectModel;
using System.Text.Json;
using TruckRadio.Application;
using TruckRadio.Domain;

namespace TruckRadio.Data;

/// <summary>Approved population radii for existing points; frozen identities stay intact.</summary>
public sealed record CentralAsiaGeographyCorrection(bool Enabled,IReadOnlyDictionary<string,double> OriginalRadii)
{
    public const string RelativePath="data/geography/ets2-quper-central-asia-v1.json";
    private static bool InScope(CoverageCity city)=>city.RegionId is "ets2:region:tajikistan" or "ets2:region:turkmenistan" or "ets2:region:uzbekistan";
    public static CentralAsiaGeographyCorrection Load(string path,CatalogPackage package)
    {
        try {
            using var input=File.OpenRead(path);JsonContract.Require(input.Length is >0 and <=131072);
            using var json=JsonDocument.Parse(input,new JsonDocumentOptions{MaxDepth=8});var root=json.RootElement;JsonContract.UniqueProperties(root);
            JsonContract.Require(root.GetProperty("schemaVersion").GetInt32()==1&&root.GetProperty("id").GetString()=="ets2-quper-central-asia-v1"&&
                root.GetProperty("snapshot").GetString()==package.Snapshot&&root.GetProperty("profileId").GetString()=="ets2:profile:quper-260");
            var originals=package.CreateMap("ets2:profile:quper-260",["ets2:array:cities_beyond","ets2:array:cities_kz"],includeLocal:false).Cities.Where(InScope).ToDictionary(c=>c.Id);
            var rows=root.GetProperty("originalCities").EnumerateArray().ToArray();
            JsonContract.Require(originals.Count==42&&rows.Length==42&&rows.Select(r=>r.GetProperty("id").GetString()).Distinct().Count()==42);
            var radii=new Dictionary<string,double>();
            foreach(var row in rows) {
                JsonContract.UniqueProperties(row);
                string id=row.GetProperty("id").GetString()!;
                JsonContract.Require(originals.TryGetValue(id,out var city));
                JsonContract.Require(row.GetProperty("gameName").GetString()==city!.GameName&&row.GetProperty("regionId").GetString()==city.RegionId&&
                    row.GetProperty("x").GetDouble()==city.X&&row.GetProperty("z").GetDouble()==city.Z&&row.GetProperty("relativeWhitenoise").GetDouble()==city.RelativeWhitenoise);
                var population=row.GetProperty("population");
                JsonContract.Require(population.ValueKind==JsonValueKind.Null||(population.ValueKind==JsonValueKind.Number&&population.TryGetInt64(out long count)&&count>=0));
                bool hold=row.GetProperty("holdOriginalRadius").GetBoolean();
                JsonContract.Require(hold==(city.GameName=="jigarband"));
                double radius;
                if(hold) {
                    JsonContract.Require(population.ValueKind==JsonValueKind.Null&&row.GetProperty("relativeRadius").GetDouble()==city.RelativeRadius);
                    radius=city.RelativeRadius;
                }else {
                    radius=PopulationRadius.LegacyCityMultiplier(population.ValueKind==JsonValueKind.Null?null:population.GetInt64());
                    JsonContract.Require(row.GetProperty("relativeRadius").GetDouble()==radius);
                }
                radii.Add(id,radius);
            }
            return new(root.GetProperty("enabled").GetBoolean(),new ReadOnlyDictionary<string,double>(radii));
        }catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException or OverflowException) {
            throw new InvalidDataException("География Центральной Азии отсутствует, повреждена или несовместима. Восстановите файл географии или отключите поправку через enabled=false.",e);
        }
    }
    public RadioMap Apply(RadioMap original)
    {
        if(!Enabled||original.ProfileId!="ets2:profile:quper-260")return original;
        var cities=original.Cities.Where(c=>!OriginalRadii.TryGetValue(c.Id,out var radius)||radius>0)
            .Select(c=>OriginalRadii.TryGetValue(c.Id,out var radius)?c with{RelativeRadius=radius}:c);
        return new(original.ProfileId,cities,original.Regions,original.Stations,original.StreamKeys,original.Favorites);
    }
}
