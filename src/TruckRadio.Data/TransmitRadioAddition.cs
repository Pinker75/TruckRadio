using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TruckRadio.Application;
using TruckRadio.Domain;

namespace TruckRadio.Data;

/// <summary>One local station over the existing Russian radio region; frozen catalog stays intact.</summary>
public sealed record TransmitRadioAddition(bool Enabled,StationEntry Station,IReadOnlyList<CoverageCity> Cities)
{
    public const string RelativePath="data/radio/ets2-quper-transmit-v1.json";
    public const string RegionId="ets2:region:transmit-vologda",StationId="station:f7019062-12b0-5034-ba99-25824f25e573";
    public static TransmitRadioAddition Load(string path,CatalogPackage package)
    {
        try {
            using var input=File.OpenRead(path);JsonContract.Require(input.Length is >0 and <=8192);
            using var json=JsonDocument.Parse(input,new JsonDocumentOptions{MaxDepth=8});var root=json.RootElement;JsonContract.UniqueProperties(root);
            JsonContract.Require(root.GetProperty("schemaVersion").GetInt32()==1&&root.GetProperty("id").GetString()=="ets2-quper-transmit-v1"&&
                root.GetProperty("snapshot").GetString()==package.Snapshot&&root.GetProperty("profileId").GetString()=="ets2:profile:quper-260");
            var region=root.GetProperty("region");var station=root.GetProperty("station");
            JsonContract.Require(region.GetProperty("id").GetString()==RegionId&&region.GetProperty("relativeRadius").GetDouble()==1.1&&
                region.GetProperty("name").GetString()=="Трансмит — Вологодская область"&&station.GetProperty("id").GetString()==StationId&&
                station.GetProperty("name").GetString()=="Радио Трансмит");
            string address=station.GetProperty("url").GetString()!;
            JsonContract.Require(address=="https://radio.transmit.ru/listen/transmit/transmit_128.mp3");
            var rows=root.GetProperty("cities").EnumerateArray().ToArray();
            JsonContract.Require(rows.Length==2&&rows.Select(row=>row.GetProperty("id").GetString()).Distinct().Count()==2);
            var cities=rows.Select(row=>{
                string name=row.GetProperty("gameName").GetString()!;
                double x=row.GetProperty("x").GetDouble(),z=row.GetProperty("z").GetDouble();
                JsonContract.Require(name is "vologda_pr" or "cherepovets"&&row.GetProperty("id").GetString()=="local:city:transmit:"+name&&
                    row.GetProperty("regionId").GetString()==RegionId&&double.IsFinite(x)&&double.IsFinite(z)&&
                    x is >75000 and <95000&&z is >-70000 and <-50000);
                double radius=PopulationRadius.ReadAndValidate(row);
                return radius==0?null:new CoverageCity("local:city:transmit:"+name,name,RegionId,x,z,radius);
            }).OfType<CoverageCity>().ToArray();
            return new(root.GetProperty("enabled").GetBoolean(),new(StationId,"Радио Трансмит",RegionId,"Трансмит — Вологодская область",address,true),Array.AsReadOnly(cities));
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException or OverflowException) {
            throw new InvalidDataException("Дополнение «Трансмит» отсутствует, повреждено или несовместимо. Восстановите файл местных станций.");
        }
    }
    public RadioMap Apply(RadioMap original,bool includeCities)
    {
        if(!Enabled||original.ProfileId!="ets2:profile:quper-260")return original;
        if(original.Regions.Any(r=>r.Id==RegionId)||original.Stations.Any(s=>s.Id==StationId)||original.Cities.Any(c=>Cities.Any(n=>n.Id==c.Id)))
            throw new InvalidDataException("Дополнение «Трансмит» уже применено к этой карте.");
        var keys=original.StreamKeys.ToDictionary(p=>p.Key,p=>p.Value);
        keys.Add(StationId,Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Station.Address!))));
        return new(original.ProfileId,includeCities?original.Cities.Concat(Cities):original.Cities,
            original.Regions.Append(new(RegionId,1.1,false)),original.Stations.Append(new(StationId,RegionId)),keys,original.Favorites);
    }
}
