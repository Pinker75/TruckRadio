using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace TruckRadio.Desktop;

public enum ShortcutAction { PlayStop, Previous, Next, VolumeDown, VolumeUp, AutoManual }
public sealed record ShortcutGesture(uint Modifiers, int VirtualKey)
{
    [JsonIgnore] public bool Valid=>Modifiers is >=1 and <=7&&VirtualKey is >=0x20 and <=0xfe&&
        VirtualKey is not (0x5b or 0x5c or 0x5d or 0x7b)&&VirtualKey is not (>=0xa0 and <=0xa5);
    [JsonIgnore] public string Label=>string.Join("+",new[]{(Modifiers&2)!=0?"Ctrl":null,(Modifiers&1)!=0?"Alt":null,
        (Modifiers&4)!=0?"Shift":null,KeyInterop.KeyFromVirtualKey(VirtualKey).ToString()}.Where(s=>s is not null));
    public static ShortcutGesture? Capture(Key key,ModifierKeys modifiers)
    {
        var gesture=new ShortcutGesture((uint)(((modifiers&ModifierKeys.Alt)!=0?1:0)|((modifiers&ModifierKeys.Control)!=0?2:0)|((modifiers&ModifierKeys.Shift)!=0?4:0)),KeyInterop.VirtualKeyFromKey(key));
        return (modifiers&ModifierKeys.Windows)==0&&gesture.Valid?gesture:null;
    }
}
public sealed class ShortcutRow(ShortcutAction action,string name):INotifyPropertyChanged
{
    public ShortcutAction Action {get;}=action;
    public string Name {get;}=name;
    private ShortcutGesture? pending;
    private string status="Не назначено";
    public ShortcutGesture? Pending {get=>pending;set{pending=value;Changed();Changed(nameof(Label));}}
    public string Label=>Pending?.Label??"Нажмите сочетание";
    public string Status {get=>status;set{status=value;Changed();}}
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName]string? name=null)=>PropertyChanged?.Invoke(this,new(name));
}

/// <summary>Independent preferences: old volume/favorites files remain compatible with rollback.</summary>
public sealed class HotkeySettingsStore(string directory)
{
    public string FilePath {get;}=Path.Combine(Path.GetFullPath(directory),"hotkeys.json");
    public string BackupPath=>FilePath+".backup";
    internal Action? BeforePublish {get;set;}
    public (Dictionary<ShortcutAction,ShortcutGesture> Bindings,string Notice) Load()
    {
        if(Read(FilePath) is {} current)return (current,"");
        if(Read(BackupPath) is {} backup)return (backup,"Сочетания загружены из резервной копии.");
        return ([],File.Exists(FilePath)||File.Exists(BackupPath)?"Настройки сочетаний повреждены. Сочетания отключены.":"");
    }
    public void Save(IReadOnlyDictionary<ShortcutAction,ShortcutGesture> bindings)
    {
        Validate(bindings);
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(new {schemaVersion=1,bindings=bindings.ToDictionary(p=>p.Key.ToString(),p=>p.Value)});
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string temporary=FilePath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){file.Write(bytes);file.Flush(true);}
            BeforePublish?.Invoke();
            if(Read(FilePath) is not null)File.Replace(temporary,FilePath,BackupPath,true);
            else File.Move(temporary,FilePath,true);
        }finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    private static Dictionary<ShortcutAction,ShortcutGesture>? Read(string path)
    {
        try {
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(file.Length is <1 or >8192)return null;
            using var document=JsonDocument.Parse(file,new JsonDocumentOptions{MaxDepth=8});
            var root=document.RootElement;var names=root.EnumerateObject().Select(p=>p.Name).ToArray();
            if(names.Length!=2||!names.ToHashSet().SetEquals(["schemaVersion","bindings"])||root.GetProperty("schemaVersion").GetInt32()!=1)return null;
            var result=new Dictionary<ShortcutAction,ShortcutGesture>();
            foreach(var row in root.GetProperty("bindings").EnumerateObject()) {
                if(!Enum.TryParse<ShortcutAction>(row.Name,out var action)||!Enum.IsDefined(action)||action.ToString()!=row.Name||result.ContainsKey(action))return null;
                var fields=row.Value.EnumerateObject().Select(p=>p.Name).ToArray();
                if(fields.Length!=2||!fields.ToHashSet().SetEquals(["Modifiers","VirtualKey"]))return null;
                result.Add(action,new(row.Value.GetProperty("Modifiers").GetUInt32(),row.Value.GetProperty("VirtualKey").GetInt32()));
            }
            Validate(result);return result;
        }catch(Exception error)when(error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or FormatException or OverflowException){return null;}
    }
    private static void Validate(IReadOnlyDictionary<ShortcutAction,ShortcutGesture> bindings)
    {
        if(bindings.Count>6||bindings.Any(p=>!Enum.IsDefined(p.Key)||p.Value is null||!p.Value.Valid)||bindings.Values.Distinct().Count()!=bindings.Count)
            throw new InvalidDataException("Invalid shortcut settings");
    }
}

internal interface IShortcutRegistration
{
    bool Register(int id,ShortcutGesture gesture);
    bool Unregister(int id);
}
internal sealed class WindowsShortcutRegistration(IntPtr window):IShortcutRegistration
{
    public bool Register(int id,ShortcutGesture gesture)=>RegisterHotKey(window,id,gesture.Modifiers|0x4000,(uint)gesture.VirtualKey); // MOD_NOREPEAT
    public bool Unregister(int id)=>UnregisterHotKey(window,id);
    [DllImport("user32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window,int id,uint modifiers,uint key);
    [DllImport("user32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window,int id);
}

internal sealed class ShortcutController:IDisposable
{
    private readonly IShortcutRegistration platform;
    private readonly HotkeySettingsStore? store;
    private readonly Action<ShortcutAction> execute;
    private readonly Dictionary<ShortcutAction,(int Id,ShortcutGesture Gesture)> active=[];
    private readonly Dictionary<ShortcutAction,ShortcutGesture> configured=[];
    private int nextId=0x1000;
    private bool disposed;
    public ShortcutRow[] Rows {get;}=[new(ShortcutAction.PlayStop,"Play / Stop"),new(ShortcutAction.Previous,"Предыдущая станция"),
        new(ShortcutAction.Next,"Следующая станция"),new(ShortcutAction.VolumeDown,"Громкость −5%"),
        new(ShortcutAction.VolumeUp,"Громкость +5%"),new(ShortcutAction.AutoManual,"Auto / Manual")];
    public ShortcutController(IShortcutRegistration platform,HotkeySettingsStore? store,Action<ShortcutAction> execute)
    {
        this.platform=platform;this.store=store;this.execute=execute;
        if(store is null)return;
        var loaded=store.Load();
        foreach(var row in Rows) {
            if(!loaded.Bindings.TryGetValue(row.Action,out var gesture)){if(loaded.Notice.Length>0)row.Status=loaded.Notice;continue;}
            row.Pending=gesture;configured.Add(row.Action,gesture);
            int id=nextId++;
            if(platform.Register(id,gesture)){active.Add(row.Action,(id,gesture));row.Status="Назначено";}
            else row.Status="Сочетание занято или недоступно. Выберите другое.";
        }
    }
    public bool Apply(ShortcutRow row,ShortcutGesture? gesture)
    {
        if(disposed)return false;
        if(!Rows.Contains(row)||gesture is not null&&!gesture.Valid)return false;
        if(gesture is not null&&configured.Any(p=>p.Key!=row.Action&&p.Value==gesture)) {row.Status="Уже назначено другой команде.";return false;}
        active.TryGetValue(row.Action,out var old);
        if(gesture is not null&&old.Gesture==gesture){row.Pending=gesture;row.Status="Назначено";return true;}
        int id=nextId++;
        if(gesture is not null&&!platform.Register(id,gesture)){row.Status="Сочетание занято или недоступно. Прежнее назначение сохранено.";return false;}
        var next=new Dictionary<ShortcutAction,ShortcutGesture>(configured);
        if(gesture is null)next.Remove(row.Action);else next[row.Action]=gesture;
        try{store?.Save(next);}
        catch(Exception error)when(error is IOException or InvalidDataException or UnauthorizedAccessException){if(gesture is not null)platform.Unregister(id);row.Status="Не удалось сохранить. Прежнее назначение сохранено.";return false;}
        if(old.Gesture is not null)platform.Unregister(old.Id);
        active.Remove(row.Action);configured.Clear();foreach(var pair in next)configured.Add(pair.Key,pair.Value);
        if(gesture is not null)active.Add(row.Action,(id,gesture));
        row.Pending=gesture;row.Status=gesture is null?"Не назначено":"Назначено";return true;
    }
    public void Handle(int id)
    {
        if(disposed)return;
        foreach(var pair in active)if(pair.Value.Id==id){execute(pair.Key);return;}
    }
    internal int? RegistrationId(ShortcutAction action)=>active.TryGetValue(action,out var registration)?registration.Id:null;
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        foreach(var row in active.Values)platform.Unregister(row.Id);
        active.Clear();
    }
}
