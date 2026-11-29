using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using TruckRadio.Application;
using TruckRadio.Domain;

namespace TruckRadio.Data;

public sealed record RussiaCityCoordinate(string MapGameName,double X,double Z);

/// <summary>Approved coordinates and map-token aliases; no merging or radius changes.</summary>
public sealed record RussiaCoordinatesCorrection(bool Enabled,IReadOnlyDictionary<string,RussiaCityCoordinate> Cities)
{
    public const string RelativePath="data/geography/ets2-quper-russia-coordinates-v1.json";
    public static RussiaCoordinatesCorrection Load(string path,CatalogPackage package)
    {
        try {
            using var input=File.OpenRead(path);JsonContract.Require(input.Length is >0 and <=131072);
            using var json=JsonDocument.Parse(input,new JsonDocumentOptions{MaxDepth=8});var root=json.RootElement;JsonContract.UniqueProperties(root);
            JsonContract.Require(root.GetProperty("schemaVersion").GetInt32()==1&&root.GetProperty("id").GetString()=="ets2-quper-russia-coordinates-v1"&&
                root.GetProperty("snapshot").GetString()==package.Snapshot&&root.GetProperty("profileId").GetString()=="ets2:profile:quper-260");
            var originals=package.CreateMap("ets2:profile:quper-260",package.Arrays.Select(a=>a.Id).ToArray(),includeLocal:false).Cities.ToDictionary(c=>c.Id);
            var rows=root.GetProperty("originalCities").EnumerateArray().ToArray();
            JsonContract.Require(rows.Length==64&&rows.Select(r=>r.GetProperty("id").GetString()).Distinct().Count()==64);
            var cities=new Dictionary<string,RussiaCityCoordinate>();
            foreach(var row in rows) {
                JsonContract.UniqueProperties(row);string id=row.GetProperty("id").GetString()!;
                JsonContract.Require(originals.TryGetValue(id,out var city));
                JsonContract.Require(city!.RegionId=="ets2:region:russia"&&row.GetProperty("regionId").GetString()==city.RegionId&&
                    row.GetProperty("gameName").GetString()==city.GameName&&row.GetProperty("x").GetDouble()==city.X&&row.GetProperty("z").GetDouble()==city.Z&&
                    row.GetProperty("relativeRadius").GetDouble()==city.RelativeRadius&&row.GetProperty("relativeWhitenoise").GetDouble()==city.RelativeWhitenoise);
                string alias=row.GetProperty("mapGameName").GetString()!;
                double x=row.GetProperty("correctedX").GetDouble(),z=row.GetProperty("correctedZ").GetDouble();
                double distance=Math.Sqrt((x-city.X)*(x-city.X)+(z-city.Z)*(z-city.Z));
                JsonContract.Require(alias is not null&&Regex.IsMatch(alias,"^[a-z0-9_]{1,12}$")&&double.IsFinite(x)&&double.IsFinite(z)&&distance is >=0 and <10000&&(distance>100||alias!=city.GameName));
                cities.Add(id,new(alias!,x,z));
            }
            return new(root.GetProperty("enabled").GetBoolean(),new ReadOnlyDictionary<string,RussiaCityCoordinate>(cities));
        }catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException or OverflowException) {
            throw new InvalidDataException("Поправка координат России отсутствует, повреждена или несовместима. Восстановите файл географии или отключите поправку через enabled=false.",e);
        }
    }
    public RadioMap Apply(RadioMap original)
    {
        if(!Enabled||original.ProfileId!="ets2:profile:quper-260")return original;
        var cities=original.Cities.Select(c=>Cities.TryGetValue(c.Id,out var target)?c with{X=target.X,Z=target.Z}:c);
        return new(original.ProfileId,cities,original.Regions,original.Stations,original.StreamKeys,original.Favorites);
    }
}
