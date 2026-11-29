using System.IO;
using System.Text.Json;

namespace TruckRadio.Desktop;

public sealed class FavoriteStationsStore(string directory)
{
    public string FilePath {get;}=Path.Combine(Path.GetFullPath(directory),"favorite-stations.json");
    public string BackupPath=>FilePath+".backup";
    internal Action? BeforePublish {get;set;}
    public (HashSet<string> Ids,string Notice) Load(IEnumerable<string> legacy)
    {
        if(Read(FilePath) is {} current)return(current,"");
        if(Read(BackupPath) is {} backup)return(backup,"Избранное восстановлено из резервной копии.");
        return(new(legacy,StringComparer.Ordinal),File.Exists(FilePath)||File.Exists(BackupPath)?"Список избранного повреждён. Восстановлены прежние предпочтения регионов.":"");
    }
    public void Save(IEnumerable<string> ids)
    {
        var values=ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();Validate(values);
        if(Read(FilePath) is {} current&&current.SetEquals(values))return;
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new{schemaVersion=1,stationIds=values});
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);string temporary=FilePath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){file.Write(bytes);file.Flush(true);}
            BeforePublish?.Invoke();
            if(Read(FilePath) is not null)File.Replace(temporary,FilePath,BackupPath,true);else File.Move(temporary,FilePath,true);
        }finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    private static void Validate(IReadOnlyList<string> ids)
    {
        if(ids.Count>4096||ids.Any(id=>id is null||!id.StartsWith("station:",StringComparison.Ordinal)||id.Length!=44||!Guid.TryParseExact(id[8..],"D",out _))||ids.Distinct(StringComparer.Ordinal).Count()!=ids.Count)
            throw new InvalidDataException("Invalid favorite station IDs");
    }
    private static HashSet<string>? Read(string path)
    {
        try {
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);if(file.Length is <1 or >262144)return null;
            using var document=JsonDocument.Parse(file,new JsonDocumentOptions{MaxDepth=4});var root=document.RootElement;
            var names=root.EnumerateObject().Select(p=>p.Name).ToArray();
            if(names.Length!=2||!names.ToHashSet().SetEquals(["schemaVersion","stationIds"])||root.GetProperty("schemaVersion").GetInt32()!=1)return null;
            var ids=root.GetProperty("stationIds").EnumerateArray().Select(v=>v.GetString()!).ToArray();Validate(ids);return new(ids,StringComparer.Ordinal);
        }catch(Exception error)when(error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or FormatException or OverflowException){return null;}
    }
}
