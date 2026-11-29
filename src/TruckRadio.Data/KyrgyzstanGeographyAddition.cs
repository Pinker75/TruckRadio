using System.Collections.ObjectModel;
using System.Text.Json;
using TruckRadio.Application;
using TruckRadio.Domain;

namespace TruckRadio.Data;

/// <summary>Collected visible Kyrgyzstan city nodes; frozen catalog stays intact.</summary>
public sealed record KyrgyzstanGeographyAddition(bool Enabled,IReadOnlyList<CoverageCity> Cities,IReadOnlyDictionary<string,double> OriginalRadii)
{
    public const string RelativePath="data/geography/ets2-quper-kyrgyzstan-cities-v1.json";
    public static KyrgyzstanGeographyAddition Load(string path,CatalogPackage package)
    {
        try {
            using var input=File.OpenRead(path);JsonContract.Require(input.Length is >0 and <=65536);
            using var json=JsonDocument.Parse(input,new JsonDocumentOptions{MaxDepth=8});var root=json.RootElement;JsonContract.UniqueProperties(root);
            JsonContract.Require(root.GetProperty("schemaVersion").GetInt32()==1&&root.GetProperty("id").GetString()=="ets2-quper-kyrgyzstan-cities-v1"&&
                root.GetProperty("snapshot").GetString()==package.Snapshot&&root.GetProperty("profileId").GetString()=="ets2:profile:quper-260");
            var rows=root.GetProperty("cities").EnumerateArray().ToArray();
            JsonContract.Require(rows.Length==1&&rows.Select(row=>row.GetProperty("id").GetString()).Distinct().Count()==1);
            var cities=rows.Select(row=>{
                JsonContract.UniqueProperties(row);
                string name=row.GetProperty("gameName").GetString()!;
                JsonContract.Require(name=="kg_kant"&&row.GetProperty("id").GetString()=="city:quper-kyrgyzstan:"+name&&
                    row.GetProperty("regionId").GetString()=="ets2:region:kyrgyzstan");
                double x=row.GetProperty("x").GetDouble(),z=row.GetProperty("z").GetDouble();
                JsonContract.Require(double.IsFinite(x)&&double.IsFinite(z)&&x is >230000 and <260000&&z is >-60000 and <-25000);
                double radius=PopulationRadius.ReadAndValidate(row);
                return radius==0?null:new CoverageCity("city:quper-kyrgyzstan:"+name,name,"ets2:region:kyrgyzstan",x,z,radius);
            }).OfType<CoverageCity>().ToArray();
            var originals=package.CreateMap("ets2:profile:quper-260",
                ["ets2:array:cities_beyond"],includeLocal:false)
                .Cities.Where(c=>c.RegionId=="ets2:region:kyrgyzstan").ToDictionary(c=>c.Id);
            var overrides=root.GetProperty("originalCities").EnumerateArray().ToArray();
            JsonContract.Require(originals.Count==7&&overrides.Length==7&&overrides.Select(row=>row.GetProperty("id").GetString()).Distinct().Count()==7);
            var radii=new Dictionary<string,double>();
            foreach(var row in overrides) {
                string id=row.GetProperty("id").GetString()!;
                JsonContract.Require(originals.TryGetValue(id,out var city));
                JsonContract.Require(row.GetProperty("gameName").GetString()==city!.GameName&&
                    row.GetProperty("regionId").GetString()==city.RegionId&&row.GetProperty("x").GetDouble()==city.X&&
                    row.GetProperty("z").GetDouble()==city.Z&&row.GetProperty("relativeWhitenoise").GetDouble()==city.RelativeWhitenoise);
                radii.Add(id,PopulationRadius.ReadAndValidate(row));
            }
            return new(root.GetProperty("enabled").GetBoolean(),Array.AsReadOnly(cities),new ReadOnlyDictionary<string,double>(radii));
        }catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException or OverflowException) {
            throw new InvalidDataException("Дополнение Кыргызстана отсутствует, повреждено или несовместимо. Восстановите файл географии или отключите дополнение через enabled=false.",e);
        }
    }
    public RadioMap Apply(RadioMap original)
    {
        if(!Enabled||original.ProfileId!="ets2:profile:quper-260")return original;
        if(original.Cities.Any(c=>Cities.Any(extra=>extra.Id==c.Id)))throw new InvalidDataException("Дополнение Кыргызстана уже применено к этой карте.");
        var corrected=original.Cities.Where(c=>!OriginalRadii.TryGetValue(c.Id,out var radius)||radius>0)
            .Select(c=>OriginalRadii.TryGetValue(c.Id,out var radius)?c with{RelativeRadius=radius}:c);
        return new(original.ProfileId,corrected.Concat(Cities),original.Regions,original.Stations,original.StreamKeys,original.Favorites);
    }
}
