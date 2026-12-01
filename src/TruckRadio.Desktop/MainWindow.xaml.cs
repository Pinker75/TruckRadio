using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Controls;

namespace TruckRadio.Desktop;

public partial class MainWindow : PlayerWindow
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool closed, closing;
    private readonly DispatcherTimer environmentTimer=new() {Interval=TimeSpan.FromSeconds(1)};
    private readonly DispatcherTimer hudTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
    private HwndSource? source;
    private bool monitoring,endpointKnown;
    private string? endpointIdentity;
    private PixelRect[] areas=[];
    private long lastResume;
    private ShortcutController? shortcuts;
    private RadioHudWindow? radioHud;
    internal ShortcutController? ShortcutBindings=>shortcuts;
    private readonly Dictionary<PlayerPanel,AuxiliaryWindow> panels=[];
    internal IReadOnlyCollection<AuxiliaryWindow> AuxiliaryWindows=>panels.Values;
    public MainWindow()
    {
        InitializeComponent();
        timer.Tick += async (_, _) => { if (DataContext is RadioViewModel vm) await vm.TickAsync(); };
        SourceInitialized+=(_,_)=> {
            var handle=new WindowInteropHelper(this).Handle;source=HwndSource.FromHwnd(handle);source?.AddHook(WindowMessage);
            if(DataContext is RadioViewModel vm){
                shortcuts=new(new WindowsShortcutRegistration(handle),vm.HotkeyStore,vm.ExecuteShortcut);
            }
        };
        environmentTimer.Tick+=async (_,_)=>await CheckEnvironment();
        hudTimer.Tick += (_, _) => {
            if (DataContext is not RadioViewModel model) return;
            var gamePid = model is { Ready: true, ShowGamePanel: true } ? model.GameProcessId : null;
            if (gamePid is not null) radioHud ??= new RadioHudWindow();
            if (radioHud?.UpdatePlacement(gamePid) == true)
                radioHud.UpdateReadout(model.Current, model.StationTitle, model.SignalTarget);
        };
        Loaded += async (_, _) => {
            timer.Start();hudTimer.Start();EnsureVisible();environmentTimer.Start();await CheckEnvironment();
        };
        StateChanged+=(_,_)=> {if(WindowState==WindowState.Normal&&!closing)EnsureVisible();};
        Closed+=(_,_)=> {environmentTimer.Stop();shortcuts?.Dispose();source?.RemoveHook(WindowMessage);source=null;};
        Closing += OnClosing;
    }
    private IntPtr WindowMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(closing)return IntPtr.Zero;
        if(message==0x0312) {
            if(!panels.Values.Any(p=>p.Panel==PlayerPanel.Shortcuts&&p.IsKeyboardFocusWithin))shortcuts?.Handle(wParam.ToInt32());
            handled=true;return IntPtr.Zero;
        }
        if(message is 0x007e or 0x02e0 or 0x001a)Dispatcher.BeginInvoke(new Action(EnsureVisible)); // display/DPI/work area
        if(message==0x0218&&DataContext is RadioViewModel vm) {
            int power=wParam.ToInt32();
            if(power==4) {_=vm.HandleEnvironmentAsync(EnvironmentInterruption.Suspend);lastResume=0;}
            if(power is 7 or 18) {
                long now=Stopwatch.GetTimestamp();
                if(lastResume==0||Stopwatch.GetElapsedTime(lastResume,now)>TimeSpan.FromSeconds(2)) {
                    lastResume=now;_=vm.HandleEnvironmentAsync(EnvironmentInterruption.Resume);
                }
            }
        }
        return IntPtr.Zero; // Let WPF/Windows continue processing the notification.
    }
    internal void EnsureVisible()
    {
        if(closing||WindowState==WindowState.Minimized)return;
        var hwnd=new WindowInteropHelper(this).Handle;if(hwnd==IntPtr.Zero)return;
        var bounds=DesktopEnvironment.WindowRect(hwnd);var current=DesktopEnvironment.WorkAreas();
        if(bounds is not {} rectangle||current.Length==0)return;
        var fit=DesktopEnvironment.Fit(rectangle,current);
        double scale=DesktopEnvironment.Dpi(hwnd)/96.0;
        MinWidth=Math.Min(380,fit.Width/scale);MinHeight=Math.Min(420,fit.Height/scale);
        if(fit==rectangle)return;
        if(WindowState==WindowState.Maximized) {
            // Normal maximized borders may extend a few pixels past the work area.
            if(DesktopEnvironment.CenterVisible(rectangle,current))return;
            WindowState=WindowState.Normal;
        }
        DesktopEnvironment.MoveWithoutActivation(hwnd,fit);
    }
    private async Task CheckEnvironment()
    {
        if(monitoring||closing)return;monitoring=true;
        try {
            var current=DesktopEnvironment.WorkAreas();
            if(!current.SequenceEqual(areas)) {areas=current;EnsureVisible();foreach(var panel in panels.Values)panel.FitToWorkArea();}
            if(DataContext is not RadioViewModel {Ready:true} vm)return;
            var audio=await Task.Run(DesktopEnvironment.DefaultAudio);
            if(closing||!audio.Known)return;
            bool changed=endpointKnown&&audio.Identity!=endpointIdentity;
            bool initiallyMissing=!endpointKnown&&audio.Identity is null;
            endpointKnown=true;endpointIdentity=audio.Identity;
            if(changed||initiallyMissing)await vm.HandleEnvironmentAsync(EnvironmentInterruption.AudioChanged,audio.Identity is not null);
        } finally {monitoring=false;}
    }
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closed) return; e.Cancel = true;
        if (closing) return; closing = true; timer.Stop();environmentTimer.Stop();shortcuts?.Dispose(); IsEnabled = false;
        hudTimer.Stop();radioHud?.Close();
        foreach(var panel in panels.Values.ToArray())panel.Close();
        try { if (DataContext is RadioViewModel vm) await vm.CloseAsync(); }
        catch { MessageBox.Show(UiText.Current.Translate("Не удалось подтвердить полное освобождение аудио. Закройте процесс TruckRadio перед повторным запуском."), "TruckRadio"); }
        finally { closed = true; _ = Dispatcher.BeginInvoke(new Action(Close)); }
    }
    public AuxiliaryWindow OpenPanel(PlayerPanel kind)
    {
        if(!Enum.IsDefined(kind))throw new ArgumentOutOfRangeException(nameof(kind));
        if(closing||DataContext is not RadioViewModel model)throw new InvalidOperationException("Player window is closing or unavailable");
        if(panels.TryGetValue(kind,out var opened)) {
            if(opened.WindowState==WindowState.Minimized)opened.WindowState=WindowState.Normal;
            opened.Activate();return opened;
        }
        var window=new AuxiliaryWindow(kind,model,shortcuts){Owner=this};panels.Add(kind,window);
        window.Closed+=(_,_)=>panels.Remove(kind);window.Loaded+=(_,_)=>PlacePanel(window);window.Show();return window;
    }
    private void PlacePanel(AuxiliaryWindow panel)
    {
        var ownerBounds=DesktopEnvironment.WindowRect(new WindowInteropHelper(this).Handle);
        var handle=new WindowInteropHelper(panel).Handle;var bounds=DesktopEnvironment.WindowRect(handle);var areas=DesktopEnvironment.WorkAreas();
        if(ownerBounds is not {} owner||bounds is not {} child||areas.Length==0)return;
        var area=areas.FirstOrDefault(a=>DesktopEnvironment.CenterVisible(owner,[a]));if(area.Width==0)area=areas[0];
        int leftGap=owner.Left-area.Left,rightGap=area.Right-owner.Right;
        int x=rightGap>=leftGap?(rightGap>=child.Width+12?owner.Right+12:area.Right-child.Width)
            :(leftGap>=child.Width+12?owner.Left-child.Width-12:area.Left);
        var fit=DesktopEnvironment.Fit(new(x,owner.Top,x+child.Width,owner.Top+child.Height),areas);
        DesktopEnvironment.MoveWithoutActivation(handle,fit);
    }
    private void OpenCatalog(object sender,RoutedEventArgs e)=>OpenPanel(PlayerPanel.Catalog);
    private void OpenShortcuts(object sender,RoutedEventArgs e)=>OpenPanel(PlayerPanel.Shortcuts);
    private void OpenSettings(object sender,RoutedEventArgs e)=>OpenPanel(PlayerPanel.Settings);
}
