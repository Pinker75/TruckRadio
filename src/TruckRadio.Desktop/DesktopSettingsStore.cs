using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using TruckRadio.Application;

namespace TruckRadio.Desktop;

public sealed record DesktopSettings(int SchemaVersion,double Volume,SelectionMode Mode,Dictionary<string,string> Favorites)
{
    public static DesktopSettings Defaults()=>new(1,.05,SelectionMode.Manual,[]);
}
public sealed record SettingsLoadResult(DesktopSettings Value,string Notice);

/// <summary>Bounded, versioned local preferences. No stream addresses or playback history.</summary>
public sealed class DesktopSettingsStore(string directory)
{
    private readonly object gate=new();
    private static readonly JsonSerializerOptions json=new() {
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,WriteIndented=true,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        Converters={new JsonStringEnumConverter<SelectionMode>(allowIntegerValues:false)}
    };
    public string FilePath {get;}=Path.Combine(Path.GetFullPath(directory),"settings.json");
    public string BackupPath {get;}=Path.Combine(Path.GetFullPath(directory),"settings.backup.json");
    private string GamePanelPath {get;}=Path.Combine(Path.GetFullPath(directory),"game-panel.json");
    // The callback is an internal interruption seam immediately before publication.
    internal Action? BeforePublish {get;set;}
    public SettingsLoadResult Load()
    {
        lock(gate) {
            if(Read(FilePath) is {} current)return new(current,"");
            if(Read(BackupPath) is {} backup) {
                try {Publish(Encode(backup),false);return new(backup,"Настройки восстановлены из резервной копии.");}
                catch(IOException) {return new(backup,"Резервные настройки загружены; восстановить файл не удалось.");}
                catch(UnauthorizedAccessException) {return new(backup,"Резервные настройки загружены; нет доступа к файлу настроек.");}
            }
            return new(DesktopSettings.Defaults(),File.Exists(FilePath)||File.Exists(BackupPath)
                ?"Настройки повреждены или несовместимы; загружены безопасные значения по умолчанию.":"");
        }
    }
    public void Save(DesktopSettings value)
    {
        var bytes=Encode(value);
        lock(gate) {
            var current=Read(FilePath);
            if(current is not null&&Encode(current).AsSpan().SequenceEqual(bytes))return;
            Publish(bytes,current is not null);
        }
    }
    internal bool LoadGamePanel()
    {
        try {
            using var stream=File.OpenRead(GamePanelPath);
            if(stream.Length!=5)return true;
            Span<byte> value=stackalloc byte[5];
            stream.ReadExactly(value);
            return !value.SequenceEqual("false"u8);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException) {return true;}
    }
    internal void SaveGamePanel(bool visible)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(GamePanelPath)!);
        string temporary=GamePanelPath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            Write(temporary,visible?"true"u8.ToArray():"false"u8.ToArray());
            File.Move(temporary,GamePanelPath,true);
        }
        finally {if(File.Exists(temporary))File.Delete(temporary);}
    }
    private static byte[] Encode(DesktopSettings value)
    {
        Validate(value);var bytes=JsonSerializer.SerializeToUtf8Bytes(value,json);
        if(bytes.Length>65536)throw new InvalidDataException("Settings size limit");return bytes;
    }
    private static void Validate(DesktopSettings value)
    {
        if(value.SchemaVersion!=1||!double.IsFinite(value.Volume)||value.Volume is <0 or >1||!Enum.IsDefined(value.Mode)||
            value.Favorites is null||value.Favorites.Count>512)throw new InvalidDataException("Invalid settings");
        foreach(var (region,station) in value.Favorites)
            if(region is null||station is null||!Regex.IsMatch(region,@"\A(?:global|ets2:region:[a-zA-Z0-9_-]{1,120})\z")||
                !Regex.IsMatch(station,@"\Astation:[a-f0-9-]{36}\z"))throw new InvalidDataException("Invalid favorite identifier");
    }
    private static DesktopSettings? Read(string path)
    {
        try {
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(stream.Length is <=0 or >65536)return null;
            using var document=JsonDocument.Parse(stream);
            var fields=document.RootElement.EnumerateObject().Select(p=>p.Name).ToArray();
            if(fields.Length!=4||!fields.ToHashSet().SetEquals(["schemaVersion","volume","mode","favorites"]))return null;
            var favorites=document.RootElement.GetProperty("favorites").EnumerateObject().Select(p=>p.Name).ToArray();
            if(favorites.Distinct().Count()!=favorites.Length)return null;
            var value=document.RootElement.Deserialize<DesktopSettings>(json);if(value is null)return null;
            Validate(value);return value;
        }
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException) {return null;}
    }
    private void Publish(byte[] bytes,bool rotateBackup)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string temporary=FilePath+"."+Guid.NewGuid().ToString("N")+".tmp";
        string backupTemporary=BackupPath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            Write(temporary,bytes);BeforePublish?.Invoke();
            if(rotateBackup)File.Replace(temporary,FilePath,BackupPath,true);
            else {
                // Never rotate a corrupt primary over the known-good backup.
                if(Read(BackupPath) is null) {Write(backupTemporary,bytes);File.Move(backupTemporary,BackupPath,true);}
                File.Move(temporary,FilePath,true);
            }
        }
        finally {
            // Only this operation's uniquely created temporary files are removed.
            if(File.Exists(temporary))File.Delete(temporary);
            if(File.Exists(backupTemporary))File.Delete(backupTemporary);
        }
    }
    private static void Write(string path,byte[] bytes)
    {
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        stream.Write(bytes);stream.Flush(true);
    }
}
