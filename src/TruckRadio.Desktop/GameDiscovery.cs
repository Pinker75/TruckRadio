using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using TruckRadio.Telemetry;

namespace TruckRadio.Desktop;

public sealed record GameConnection(TelemetryEndpoint Endpoint,Func<bool> Available);

// Reads only the approved game installation and bounded sections of its existing log.
internal sealed class GameDiscovery
{
    private readonly string? root;
    internal GameDiscovery(string? root=null) { this.root=root; }
    internal static (string Exe,string Log) Installation(string? root)
    {
        if(File.Exists(GameConnectionSettings.ConfigPath)) {
            var saved=GameConnectionSettings.Read(GameConnectionSettings.ConfigPath);return (saved.ExePath,saved.LogPath);
        }
        var path=root is null?null:Path.Combine(root,"ets2-connection.json");
        if(path is not null&&!File.Exists(path)&&File.Exists(Path.Combine(root!,"audio/audio-min-manifest.json")))throw new InvalidDataException("Выберите папку ETS2 в настройках.");
        if(path is null||!File.Exists(path))return (PilotProcess.Exe,LogPath);
        if(new FileInfo(path).Length>16384)throw new InvalidDataException("Connection configuration is too large");
        using var json=JsonDocument.Parse(File.ReadAllBytes(path));
        var exe=json.RootElement.GetProperty("exePath").GetString();
        var log=json.RootElement.GetProperty("logPath").GetString();
        if(string.IsNullOrWhiteSpace(exe)||string.IsNullOrWhiteSpace(log)||!Path.IsPathFullyQualified(exe)||!Path.IsPathFullyQualified(log)||
            !string.Equals(Path.GetFileName(exe),"eurotrucks2.exe",StringComparison.OrdinalIgnoreCase)||
            !string.Equals(Path.GetFileName(log),"game.log.txt",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Specify absolute ETS2 executable and log paths");
        return (Path.GetFullPath(exe),Path.GetFullPath(log));
    }
    internal static readonly string LogPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "Euro Truck Simulator 2","game.log.txt");
    private readonly Stopwatch clock=Stopwatch.StartNew();
    private long nextProbe;
    private PilotProcess? process;
    private GameConnection? connection;
    private int resetRequested;
    internal void Reset()=>Interlocked.Exchange(ref resetRequested,1);
    internal string Status {get;private set;}="Ожидание ETS2";
    internal GameConnection? Poll()
    {
        // Settings can be saved on the UI thread while discovery is reading on its worker.
        if(Interlocked.Exchange(ref resetRequested,0)!=0){connection=null;process=null;nextProbe=0;}
        if(connection is not null&&connection.Available())return connection;
        connection=null;
        if(clock.ElapsedMilliseconds<nextProbe)return null;
        nextProbe=clock.ElapsedMilliseconds+1000;
        try {
            var installation=Installation(root);
            var matches=new List<int>();
            foreach(var candidate in Process.GetProcessesByName("eurotrucks2"))using(candidate) {
                if(!candidate.HasExited&&string.Equals(candidate.MainModule?.FileName,installation.Exe,StringComparison.OrdinalIgnoreCase))matches.Add(candidate.Id);
            }
            if(matches.Count!=1){process=null;Status=matches.Count==0?"Ожидание ETS2":"Обнаружено несколько процессов ETS2";return null;}
            if(process is null||!process.Available())process=new(matches[0],installation.Exe);
            var log=new FileInfo(installation.Log);
            if(!log.Exists||log.LastWriteTimeUtc<process.StartedUtc.AddSeconds(-2)){Status="Ожидание журнала текущего сеанса ETS2";return null;}
            var endpoint=Parse(ReadLog(installation.Log),matches[0]);
            if(endpoint is null){Status="Ожидание телеметрии ETS2 · загрузите профиль";return null;}
            connection=new(endpoint,process.Available);Status="Подключение к ETS2";return connection;
        }catch(InvalidDataException error) {
            process=null;Status=error.Message;return null;
        }catch(Exception error) when(error is JsonException or KeyNotFoundException) {
            process=null;Status="Выберите и проверьте ETS2 в настройках подключения";return null;
        }catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) {
            process=null;Status="Не удалось подтвердить сеанс ETS2 · повторная проверка";return null;
        }
    }
    internal static TelemetryEndpoint? Parse(string text,int pid)
    {
        var pattern=@"Local\\TruckRadio\.Telemetry\.v1\.ets2\."+Regex.Escape(pid.ToString(System.Globalization.CultureInfo.InvariantCulture))+@"\.([0-9a-f]{32})(?![0-9a-f])";
        var ids=Regex.Matches(text,pattern).Select(m=>m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToArray();
        return ids.Length==1&&Guid.TryParseExact(ids[0],"N",out var id)&&id!=Guid.Empty?new(pid,id):null;
    }
    private static string ReadLog(string path)
    {
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        var length=input.Length;var offsets=length>1048576?new[]{0L,Math.Max(1048576,length-1048576)}:new[]{0L};
        var text=new StringBuilder();
        foreach(var offset in offsets){input.Position=offset;var bytes=new byte[(int)Math.Min(1048576,length-offset)];int count=0,read;
            while(count<bytes.Length&&(read=input.Read(bytes,count,bytes.Length-count))>0)count+=read;
            text.AppendLine(Encoding.UTF8.GetString(bytes,0,count));}
        return text.ToString();
    }
}
