using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace TruckRadio.Desktop;

internal sealed record GameInstallation(string ExePath,string LogPath);

internal sealed class TelemetryInstaller(string bridge,Func<bool>? running=null)
{
    internal const string BridgeHash="4bab482d4343a09be85ddcc6c8b86a60877f6de2bd7a59c8265c0e60555320bf";
    internal const string PreviousBridgeHash="9fb001499e8d2cb6d739a65423e1a4a39067e8c85a14455b912dd1db248ab308";
    internal static string Hash(string path) {using var stream=File.OpenRead(path);return Convert.ToHexStringLower(SHA256.HashData(stream));}
    internal static bool GameRunning()
    {
        var processes=Process.GetProcessesByName("eurotrucks2");
        try{return processes.Length>0;}finally{foreach(var process in processes)process.Dispose();}
    }
    internal static void PlainPath(string path)
    {
        for(var current=Path.GetFullPath(path);current is not null;current=Path.GetDirectoryName(current))
            if((File.Exists(current)||Directory.Exists(current))&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Путь содержит ссылку или перенаправление. Выберите обычную папку игры.");
    }
    internal Version Validate(string exe)=>GameExecutable.Validate(exe);
    internal string Install(GameInstallation installation)
    {
        if((running??GameRunning)())throw new IOException("Закройте ETS2 перед установкой телеметрии.");
        Validate(installation.ExePath);
        using var input=new FileStream(bridge,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(Convert.ToHexStringLower(SHA256.HashData(input))!=BridgeHash)throw new InvalidDataException("Файл телеметрии в комплекте повреждён. Установка отменена.");
        input.Position=0;
        var folder=Path.Combine(Path.GetDirectoryName(installation.ExePath)!,"plugins");
        var destination=Path.Combine(folder,"TruckRadio.TelemetryBridge.dll");
        PlainPath(destination);
        if(File.Exists(destination)) {
            var installedHash=Hash(destination);
            if(installedHash==BridgeHash)return "Телеметрия уже установлена. Запустите ETS2 и загрузите профиль.";
            if(installedHash==PreviousBridgeHash)throw new IOException("Установлена прежняя телеметрия TruckRadio для ETS2 1.61. При закрытой игре сохраните TruckRadio.TelemetryBridge.dll из bin/win_x64/plugins вне папки plugins, затем повторите установку новой телеметрии.");
            throw new IOException("В игре уже есть другой файл TruckRadio.TelemetryBridge.dll. Он не заменён. Сохраните его отдельно перед установкой.");
        }
        Directory.CreateDirectory(folder);PlainPath(destination);
        if((running??GameRunning)())throw new IOException("ETS2 запущена. Закройте игру перед установкой.");
        // CreateNew never overwrites a file, even if it appeared after the existence check.
        using(var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
            try {input.CopyTo(output);output.Flush(true);}
            catch {output.Dispose();File.Delete(destination);throw;}
        }
        if(Hash(destination)!=BridgeHash)throw new IOException("Контрольная сумма установленного файла не совпала. Проверьте папку plugins.");
        return "Телеметрия установлена. Запустите ETS2 и загрузите профиль.";
    }
}

public sealed class GameConnectionSettings : INotifyPropertyChanged
{
    private readonly string root;
    private readonly TelemetryInstaller? installer;
    private string gameFolder="",logPath="",notice="Выберите папку ETS2 и сохраните подключение.";
    private GameInstallation? saved;
    private bool busy;
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName]string? name=null)=>PropertyChanged?.Invoke(this,new(name));
    internal static string ConfigPath=>Path.Combine(RunDiagnostics.DirectoryPath is {} diagnostic?Path.Combine(diagnostic,"settings"):
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TruckRadio"),"ets2-connection.json");
    public string GameFolder {get=>gameFolder;set {gameFolder=value;Changed();Changed(nameof(CanInstall));}}
    public string LogPath {get=>logPath;set {logPath=value;Changed();Changed(nameof(CanInstall));}}
    public string Notice {get=>notice;private set {notice=value;Changed();}}
    public bool Busy {get=>busy;private set {busy=value;Changed();Changed(nameof(CanInstall));Changed(nameof(CanEdit));}}
    public bool CanEdit=>!Busy;
    public bool CanInstall=>!Busy&&saved is not null&&GameFolder==FolderOf(saved.ExePath)&&LogPath==saved.LogPath;
    internal Action? ConnectionChanged {get;set;}
    private static string FolderOf(string exe)=>Directory.GetParent(Path.GetDirectoryName(exe)!)?.Parent?.FullName??Path.GetDirectoryName(exe)!;
    internal static GameInstallation Read(string path)
    {
        if(new FileInfo(path).Length>16384)throw new InvalidDataException("Настройки подключения повреждены.");
        using var json=JsonDocument.Parse(File.ReadAllBytes(path));
        var exe=json.RootElement.GetProperty("exePath").GetString();var log=json.RootElement.GetProperty("logPath").GetString();
        if(string.IsNullOrWhiteSpace(exe)||string.IsNullOrWhiteSpace(log)||!Path.IsPathFullyQualified(exe)||!Path.IsPathFullyQualified(log)||
           !string.Equals(Path.GetFileName(exe),"eurotrucks2.exe",StringComparison.OrdinalIgnoreCase)||
           !string.Equals(Path.GetFileName(log),"game.log.txt",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Выберите пути ETS2 в настройках.");
        return new(Path.GetFullPath(exe),Path.GetFullPath(log));
    }
    internal GameConnectionSettings(string root,TelemetryInstaller? installer=null)
    {
        this.root=root;this.installer=installer;
        LogPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"Euro Truck Simulator 2","game.log.txt");
        var path=File.Exists(ConfigPath)?ConfigPath:Path.Combine(root,"ets2-connection.json");
        try {
            if(File.Exists(path)) {var value=Read(path);GameFolder=FolderOf(value.ExePath);LogPath=value.LogPath;Notice="Подключение загружено. Нажмите «Сохранить и проверить», чтобы разрешить установку.";}
        }catch(Exception e) when(IsExpected(e)){Notice="Выберите пути ETS2 заново и сохраните подключение.";}
    }
    internal static bool IsExpected(Exception e)=>e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException or KeyNotFoundException or InvalidOperationException or System.ComponentModel.Win32Exception;
    private string Bridge=>File.Exists(Path.Combine(root,"Подключение телеметрии ETS2/TruckRadio.TelemetryBridge.dll"))
        ?Path.Combine(root,"Подключение телеметрии ETS2/TruckRadio.TelemetryBridge.dll"):Path.Combine(root,"lab/stage3c/native/TruckRadio.TelemetryBridge.dll");
    private TelemetryInstaller Installer=>installer??new(Bridge);
    public async Task SaveAsync()
    {
        if(Busy)return;Busy=true;saved=null;Notice="Проверяем папку игры и сохраняем подключение…";
        var folder=GameFolder;var log=LogPath;
        try {
            var validated=await Task.Run(()=>{
                if(string.IsNullOrWhiteSpace(folder)||!Path.IsPathFullyQualified(folder))throw new InvalidDataException("Выберите папку установленной ETS2.");
                var exe=Path.Combine(Path.GetFullPath(folder),"bin/win_x64/eurotrucks2.exe");var version=Installer.Validate(exe);
                if(string.IsNullOrWhiteSpace(log)||!Path.IsPathFullyQualified(log)||!string.Equals(Path.GetFileName(log),"game.log.txt",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Выберите game.log.txt или его будущий путь в папке документов ETS2.");
                if(File.Exists(log)){using var input=new FileStream(log,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);}
                return (Installation:new GameInstallation(exe,Path.GetFullPath(log)),Version:version);
            });
            var value=validated.Installation;
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            var temporary=ConfigPath+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {File.WriteAllText(temporary,JsonSerializer.Serialize(value,new JsonSerializerOptions {PropertyNamingPolicy=JsonNamingPolicy.CamelCase,WriteIndented=true}));File.Move(temporary,ConfigPath,true);}
            finally {if(File.Exists(temporary))File.Delete(temporary);}
            saved=value;GameFolder=FolderOf(value.ExePath);LogPath=value.LogPath;
            ConnectionChanged?.Invoke();
            Notice=File.Exists(log)?"Пути сохранены и проверены. Можно установить телеметрию.":"Пути сохранены. Журнал появится после запуска ETS2. Можно установить телеметрию.";
            Notice+=" "+TruckRadio.Application.GameCompatibility.Describe(validated.Version)+". Совместимость подтвердится при получении телеметрии.";
        }catch(Exception e) when(IsExpected(e)){Notice=e is UnauthorizedAccessException?"Нет доступа к выбранным файлам или настройкам.":e.Message;}
        finally{Busy=false;}
    }
    public async Task InstallAsync()
    {
        if(!CanInstall)return;
        var value=saved!;Busy=true;Notice="Проверяем и устанавливаем телеметрию…";
        try {Notice=await Task.Run(()=>Installer.Install(value));}
        catch(Exception e) when(IsExpected(e)){Notice=e is UnauthorizedAccessException?"Нет прав записи в папку игры. Используйте ручную установку по инструкции.":e.Message;}
        finally {Busy=false;}
    }
}
