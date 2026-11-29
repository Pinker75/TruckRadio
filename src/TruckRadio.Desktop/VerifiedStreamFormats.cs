using System.IO;
using System.Text.Json;
using TruckRadio.Audio;
using TruckRadio.Data;

namespace TruckRadio.Desktop;

internal static class VerifiedStreamFormats
{
    internal static IReadOnlyDictionary<string,AudioFormat> Load(string root,CatalogPackage package)
    {
        try {
            var path=Path.Combine(root,"data/playback/verified-formats.json");
            using var stream=File.OpenRead(path);if(stream.Length>1048576)return new Dictionary<string,AudioFormat>();
            using var json=JsonDocument.Parse(stream);var data=json.RootElement;
            if(data.GetProperty("schemaVersion").GetInt32()!=1||data.GetProperty("catalogSnapshot").GetString()!=package.Snapshot)return new Dictionary<string,AudioFormat>();
            var byStream=new Dictionary<string,AudioFormat>();
            foreach(var row in data.GetProperty("streams").EnumerateArray()) {
                string id=row.GetProperty("streamId").GetString()!;
                if(!Enum.TryParse<AudioFormat>(row.GetProperty("format").GetString(),out var format)||!Enum.IsDefined(format)||format==AudioFormat.Auto||!byStream.TryAdd(id,format))return new Dictionary<string,AudioFormat>();
            }
            return package.Stations.Where(s=>s.StreamId is {} id&&byStream.ContainsKey(id)).ToDictionary(s=>s.Id,s=>byStream[s.StreamId!]);
        } catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException) {return new Dictionary<string,AudioFormat>();}
    }
}
