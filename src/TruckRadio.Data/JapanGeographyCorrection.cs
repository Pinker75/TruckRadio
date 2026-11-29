using System.Text.Json;
using TruckRadio.Application;

namespace TruckRadio.Data;

/// <summary>Approved approximate Quper placement, applied only to a fresh catalogue projection.</summary>
public sealed record JapanGeographyCorrection(bool Enabled)
{
    public const string RelativePath="data/geography/ets2-quper-japan-translation-v1.json";
    public const string ArrayId="ets2:array:cities_japan";
    public const double OffsetX=-3442.37166069448;
    public const double OffsetZ=-12907.978660672161;
    public static JapanGeographyCorrection Load(string path,CatalogPackage package)
    {
        try {
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            JsonContract.Require(input.Length is >0 and <=4096);
            using var document=JsonDocument.Parse(input,new JsonDocumentOptions{MaxDepth=4});
            var value=document.RootElement;JsonContract.UniqueProperties(value);
            JsonContract.Require(value.EnumerateObject().Select(p=>p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(
                ["schemaVersion","id","snapshot","profileId","arrayId","enabled","offsetX","offsetZ"]));
            JsonContract.Require(value.GetProperty("schemaVersion").GetInt32()==1&&
                value.GetProperty("id").GetString()=="ets2-quper-japan-translation-v1"&&
                package.Snapshot=="71f3e7ffae737729dde78be5e8b6dac88643b29d3da1a006a2724764d09ed7cd"&&
                value.GetProperty("snapshot").GetString()==package.Snapshot&&
                value.GetProperty("profileId").GetString()=="ets2:profile:quper-260"&&
                value.GetProperty("arrayId").GetString()==ArrayId&&
                value.GetProperty("offsetX").GetDouble()==OffsetX&&value.GetProperty("offsetZ").GetDouble()==OffsetZ);
            return new(value.GetProperty("enabled").GetBoolean());
        }catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException or OverflowException) {
            throw new InvalidDataException("Поправка географии Японии отсутствует, повреждена или несовместима. Auto недоступен. Восстановите файл поправки или явно отключите её через enabled=false.",error);
        }
    }
    public RadioMap Apply(RadioMap original,CatalogPackage package)
    {
        if(!Enabled||original.ProfileId!="ets2:profile:quper-260")return original;
        var ids=package.CreateMap(original.ProfileId,[ArrayId],includeLocal:false).Cities.Select(c=>c.Id).ToHashSet(StringComparer.Ordinal);
        return new(original.ProfileId,original.Cities.Select(c=>ids.Contains(c.Id)?c with{X=c.X+OffsetX,Z=c.Z+OffsetZ}:c),
            original.Regions,original.Stations,original.StreamKeys,original.Favorites);
    }
}
