using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using TruckRadio.Application;

namespace TruckRadio.Desktop;

internal partial class RadioHudWindow : Window
{
    private const int ExtendedStyle = -20;
    private const long PassMouseThrough = 0x20;
    private const long NoActivate = 0x08000000;
    private const uint OwnerWindow = 4;
    private const int PanelWidth = 352;
    private const int PanelHeight = 40;
    private const int Inset = 14;
    private const int MinimumWidth = 300;
    private readonly Func<IntPtr> foregroundWindow;
    private bool canShow;
    private CoordinatorSnapshot? lastState;
    private string lastStation = "";
    private double? lastSignal;

    internal RadioHudWindow(Func<IntPtr>? foregroundWindow = null)
    {
        this.foregroundWindow = foregroundWindow ?? GetForegroundWindow;
        InitializeComponent();
        System.ComponentModel.PropertyChangedEventHandler languageChanged = (_, e) => {
            if (e.PropertyName == nameof(UiText.Revision)) UpdateReadout(lastState, lastStation, lastSignal);
        };
        UiText.Current.PropertyChanged += languageChanged;
        Closed += (_, _) => UiText.Current.PropertyChanged -= languageChanged;
        SourceInitialized += (_, _) => {
            var handle = new WindowInteropHelper(this).Handle;
            var flags = GetWindowLongPtr(handle, ExtendedStyle).ToInt64() | PassMouseThrough | NoActivate;
            SetWindowLongPtr(handle, ExtendedStyle, new IntPtr(flags));
            canShow = (GetWindowLongPtr(handle, ExtendedStyle).ToInt64() & flags) == flags;
        };
    }

    internal void UpdateReadout(CoordinatorSnapshot? state, string station, double? signal)
    {
        lastState=state;lastStation=station;lastSignal=signal;
        var label = state switch {
            null or { PlayRequested: false } => "Радио выключено",
            { Playback: PlaybackState.NoStation or PlaybackState.WaitingForStations } => "Нет сигнала",
            { Playback: PlaybackState.AllStreamsFailed or PlaybackState.AddressQuarantined } => "Эфир недоступен",
            { Playback: PlaybackState.RetryWaiting } => "Переподключение…",
            { StationId: null } => "Подключение…",
            _ => station
        };
        StationText.Text = state is { PlayRequested: true, StationId: not null,
            Playback: not (PlaybackState.NoStation or PlaybackState.WaitingForStations or PlaybackState.AllStreamsFailed or PlaybackState.AddressQuarantined or PlaybackState.RetryWaiting) }
            ? label : UiText.Current.Translate(label);
        SignalText.Text = state is { PlayRequested: true, StationId: not null } && signal is double percent
            ? $"{percent:0}%" : "—";
        ModeText.Text = UiText.Current.Translate(state?.Mode == SelectionMode.Auto ? "Авто" : "Вручную");
    }

    internal bool UpdatePlacement(int? gamePid)
    {
        if (gamePid is null) return HidePanel();
        var game = foregroundWindow();
        if (game == IntPtr.Zero || GetWindowThreadProcessId(game, out var pid) == 0 ||
            pid != gamePid.Value || GetWindow(game, OwnerWindow) != IntPtr.Zero || IsIconic(game) ||
            !GetClientRect(game, out var client) || !ClientToScreen(game, ref client.TopLeft)) return HidePanel();

        var dpi = DesktopEnvironment.Dpi(game);
        int Scale(int value) => (int)Math.Round(value * dpi / 96.0);
        var inset = Scale(Inset);
        var width = Math.Min(Scale(PanelWidth), client.BottomRight.X - 2 * inset);
        var height = Scale(PanelHeight);
        if (width < Scale(MinimumWidth) || client.BottomRight.Y < height + 2 * inset) return HidePanel();

        int left = client.TopLeft.X + (client.BottomRight.X - width) / 2;
        int top = client.TopLeft.Y + inset;
        PixelRect target = new(left, top, left + width, top + height);
        var handle = new WindowInteropHelper(this).EnsureHandle();
        if (!canShow || (DesktopEnvironment.WindowRect(handle) != target && !DesktopEnvironment.MoveWithoutActivation(handle, target)) ||
            foregroundWindow() != game) return HidePanel();
        if (!IsVisible) Show();
        return true;
    }

    private bool HidePanel()
    {
        if (IsVisible) Hide();
        return false;
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public NativePoint TopLeft, BottomRight; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rectangle);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
}
