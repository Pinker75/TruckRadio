using System.Runtime.InteropServices;

namespace TruckRadio.Desktop;

internal readonly record struct PixelRect(int Left,int Top,int Right,int Bottom)
{
    public int Width=>Right-Left;
    public int Height=>Bottom-Top;
}
internal static class DesktopEnvironment
{
    [StructLayout(LayoutKind.Sequential)]private struct NativeRect {public int Left,Top,Right,Bottom;public readonly PixelRect Value=>new(Left,Top,Right,Bottom);}
    [StructLayout(LayoutKind.Sequential)]private struct MonitorInfo {public int Size;public NativeRect Monitor,Work;public uint Flags;}
    private delegate bool MonitorCallback(IntPtr monitor,IntPtr dc,IntPtr rect,IntPtr data);
    public static PixelRect[] WorkAreas()
    {
        var result=new List<PixelRect>();
        MonitorCallback callback=(monitor,_,_,_)=> {
            var info=new MonitorInfo {Size=Marshal.SizeOf<MonitorInfo>()};
            if(GetMonitorInfoW(monitor,ref info)&&info.Work.Value is {Width:>0,Height:>0} area)result.Add(area);
            return true;
        };
        if(!EnumDisplayMonitors(IntPtr.Zero,IntPtr.Zero,callback,IntPtr.Zero))return [];
        return result.ToArray();
    }
    public static PixelRect? WindowRect(IntPtr hwnd)=>GetWindowRect(hwnd,out var r)?r.Value:null;
    public static bool CenterVisible(PixelRect window,IReadOnlyList<PixelRect> areas)
    {
        double x=window.Left+window.Width/2.0,y=window.Top+window.Height/2.0;
        return areas.Any(a=>x>=a.Left&&x<a.Right&&y>=a.Top&&y<a.Bottom);
    }
    public static PixelRect Fit(PixelRect window,IReadOnlyList<PixelRect> areas)
    {
        if(areas.Count==0)return window;
        double Area(PixelRect r)=>Math.Max(0,Math.Min((double)window.Right,r.Right)-Math.Max(window.Left,r.Left))*
            Math.Max(0,Math.Min((double)window.Bottom,r.Bottom)-Math.Max(window.Top,r.Top));
        double Distance(PixelRect r)=>Math.Pow(Math.Max(0,Math.Max((double)r.Left-window.Right,(double)window.Left-r.Right)),2)+
            Math.Pow(Math.Max(0,Math.Max((double)r.Top-window.Bottom,(double)window.Top-r.Bottom)),2);
        var area=areas.OrderByDescending(Area).ThenBy(Distance).First();
        int width=Math.Min(Math.Max(1,window.Width),area.Width),height=Math.Min(Math.Max(1,window.Height),area.Height);
        int left=Math.Clamp(window.Left,area.Left,area.Right-width),top=Math.Clamp(window.Top,area.Top,area.Bottom-height);
        return new(left,top,left+width,top+height);
    }
    public static bool MoveWithoutActivation(IntPtr hwnd,PixelRect rectangle)=>SetWindowPos(hwnd,IntPtr.Zero,
        rectangle.Left,rectangle.Top,rectangle.Width,rectangle.Height,0x0004|0x0010); // NOZORDER | NOACTIVATE
    public static uint Dpi(IntPtr hwnd)=>Math.Max(96,GetDpiForWindow(hwnd));

    // A new enumerator belongs to this call; endpoint IDs remain in memory only.
    public static (bool Known,string? Identity) DefaultAudio()
    {
        object? instance=null;
        try {
            var type=Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"),true)!;
            instance=Activator.CreateInstance(type)!;var devices=(IDeviceEnumerator)instance;
            string? Get(int role) {
                int result=devices.GetDefaultAudioEndpoint(0,role,out var device);
                if(result==unchecked((int)0x80070490))return null; // E_NOTFOUND
                Marshal.ThrowExceptionForHR(result);
                try {
                    Marshal.ThrowExceptionForHR(device.GetId(out var id));
                    try {return Marshal.PtrToStringUni(id);}
                    finally {Marshal.FreeCoTaskMem(id);}
                } finally {Marshal.FinalReleaseComObject(device);}
            }
            var console=Get(0);var multimedia=Get(1);
            return(true,console is null&&multimedia is null?null:console+"|"+multimedia);
        }
        catch(Exception error) when(error is COMException or InvalidCastException or TypeLoadException) {return(false,null);}
        finally {if(instance is not null&&Marshal.IsComObject(instance))Marshal.FinalReleaseComObject(instance);}
    }
    [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        [PreserveSig]int EnumAudioEndpoints(int flow,uint state,out IntPtr collection);
        [PreserveSig]int GetDefaultAudioEndpoint(int flow,int role,out IDevice device);
    }
    [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig]int Activate(ref Guid iid,uint context,IntPtr activation,out IntPtr result);
        [PreserveSig]int OpenPropertyStore(int access,out IntPtr properties);
        [PreserveSig]int GetId(out IntPtr id);
    }
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool EnumDisplayMonitors(IntPtr dc,IntPtr clip,MonitorCallback callback,IntPtr data);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetMonitorInfoW(IntPtr monitor,ref MonitorInfo info);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetWindowRect(IntPtr hwnd,out NativeRect rectangle);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")]private static extern uint GetDpiForWindow(IntPtr hwnd);
}
