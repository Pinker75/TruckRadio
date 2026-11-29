using System.Collections.ObjectModel;
using System.Text.Json;
using TruckRadio.Application;
using TruckRadio.Domain;

namespace TruckRadio.Data;

/// <summary>Collected visible Kazakhstan city nodes; frozen catalog stays intact.</summary>
public sealed record KazakhstanGeographyAddition(bool Enabled,IReadOnlyList<CoverageCity> Cities,IReadOnlyDictionary<string,double> OriginalRadii)
{
    public const string RelativePath="data/geography/ets2-quper-kazakhstan-cities-v1.json";
    public static KazakhstanGeographyAddition Load(string path,CatalogPackage package)
    {
        try {
            using var input=File.OpenRead(path);JsonContract.Require(input.Length is >0 and <=65536);
            using var json=JsonDocument.Parse(input,new JsonDocumentOptions{MaxDepth=8});var root=json.RootElement;JsonContract.UniqueProperties(root);
            JsonContract.Require(root.GetProperty("schemaVersion").GetInt32()==1&&root.GetProperty("id").GetString()=="ets2-quper-kazakhstan-cities-v1"&&
                root.GetProperty("snapshot").GetString()==package.Snapshot&&root.GetProperty("profileId").GetString()=="ets2:profile:quper-260");
            var rows=root.GetProperty("cities").EnumerateArray().ToArray();
            JsonContract.Require(rows.Length==46&&rows.Select(row=>row.GetProperty("id").GetString()).Distinct().Count()==46);
            var cities=rows.Select(row=>{
                JsonContract.UniqueProperties(row);
                string name=row.GetProperty("gameName").GetString()!;
                JsonContract.Require(name is "semey" or "pavlodar" or "zhaltyr" or "astana" or "kosshy" or "vishnevka" or
                    "ereymentau" or "kievka" or "osakarovka" or "molodezhniy" or "temirtau" or "shahtinsk" or "saran" or "karaganda" or "abai" or
                    "akadyr" or "akshatau" or "aksuayuly" or "atasu" or "kayrakty" or "koktenkol" or "karazhal" or "zhairem" or "akzhal" or
                    "shalginskii" or "zhambyl" or "aralsk" or "arkalyk" or "atbasar" or "shalkar" or "petropavl" or "embi" or "kalybay" or
                    "kokshetau" or "amantogay" or "aysary" or "novonezhinka" or "satpayev" or "sholaksay" or "talapker" or "zhezdy" or
                    "zhezqazghan" or "kz_kenen" or "kz_otar" or "almaty" or "kashkanteniz"&&
                    row.GetProperty("id").GetString()=="city:quper-kazakhstan:"+name&&
                    row.GetProperty("regionId").GetString()=="ets2:region:kazakhstan");
                double x=row.GetProperty("x").GetDouble(),z=row.GetProperty("z").GetDouble();
                JsonContract.Require(double.IsFinite(x)&&double.IsFinite(z)&&x is >170000 and <240000&&z is >-110000 and <-30000);
                double radius=PopulationRadius.ReadAndValidate(row);
                return radius==0?null:new CoverageCity("city:quper-kazakhstan:"+name,name,"ets2:region:kazakhstan",x,z,radius);
            }).OfType<CoverageCity>().ToArray();
            var originals=package.CreateMap("ets2:profile:quper-260",
                ["ets2:array:cities_kz","ets2:array:cities_caucasus","ets2:array:cities_sibir","ets2:array:cities_beyond"],includeLocal:false)
                .Cities.Where(c=>c.RegionId=="ets2:region:kazakhstan").ToDictionary(c=>c.Id);
            var overrides=root.GetProperty("originalCities").EnumerateArray().ToArray();
            JsonContract.Require(originals.Count==39&&overrides.Length==39&&overrides.Select(row=>row.GetProperty("id").GetString()).Distinct().Count()==39);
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
            throw new InvalidDataException("Дополнение Казахстана отсутствует, повреждено или несовместимо. Восстановите файл географии или отключите дополнение через enabled=false.",e);
        }
    }
    public RadioMap Apply(RadioMap original)
    {
        if(!Enabled||original.ProfileId!="ets2:profile:quper-260")return original;
        if(original.Cities.Any(c=>Cities.Any(extra=>extra.Id==c.Id)))throw new InvalidDataException("Дополнение Казахстана уже применено к этой карте.");
        var corrected=original.Cities.Where(c=>!OriginalRadii.TryGetValue(c.Id,out var radius)||radius>0)
            .Select(c=>OriginalRadii.TryGetValue(c.Id,out var radius)?c with{RelativeRadius=radius}:c);
        return new(original.ProfileId,corrected.Concat(Cities),original.Regions,original.Stations,original.StreamKeys,original.Favorites);
    }
}
