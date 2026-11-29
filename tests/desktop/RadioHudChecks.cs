using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TruckRadio.Application;
using TruckRadio.Desktop;
using TruckRadio.Domain;
using SelectionMode = TruckRadio.Application.SelectionMode;

internal static partial class Program
{
    private static async Task RadioHudChecks()
    {
        var game = new Window { Style = null, Width = 720, Height = 380, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Topmost = true, ShowActivated = false };
        var foreground = IntPtr.Zero;
        var hud = new RadioHudWindow(() => foreground);
        try {
            game.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var gameHandle = new WindowInteropHelper(game).Handle;
            foreground = gameHandle;
            var actualForeground = HudForeground();

            var state = new CoordinatorSnapshot(1, ConnectionState.Driving, SelectionMode.Auto,
                true, PlaybackState.Playing, "test-station", null, 1, "", 0.3);
            hud.UpdateReadout(state, "Radio Nova", 82);
            Assert(hud.UpdatePlacement(Environment.ProcessId), "HUD appears for the matching foreground process");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert(HudForeground() == actualForeground, "HUD preserves foreground focus");
            var handle = new WindowInteropHelper(hud).Handle;
            var bounds = DesktopEnvironment.WindowRect(handle)!.Value;
            var gameBounds = DesktopEnvironment.WindowRect(gameHandle)!.Value;
            Assert(Math.Abs((bounds.Left + bounds.Right) - (gameBounds.Left + gameBounds.Right)) <= 2 &&
                bounds.Top > gameBounds.Top && bounds.Top - gameBounds.Top < 100, "HUD is centered near the top of the game client");
            var hit = HudWindowFromPoint(new HudPoint(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2));
            Assert(hit == gameHandle, "HUD passes mouse hit testing through to the game");
            string Read(string name) => ((TextBlock)hud.FindName(name)).Text;
            Assert(Read("StationText") == "Radio Nova" && Read("SignalText") == "82%" && Read("ModeText") == "Авто", "HUD shows station, reception and mode");

            var dpi = DesktopEnvironment.Dpi(handle);
            var bitmap = new RenderTargetBitmap(bounds.Width, bounds.Height, dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render((Visual)hud.Content);
            using (var image = File.Create(Path.Combine(lab, "radio-hud.png"))) {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                encoder.Save(image);
            }

            hud.UpdateReadout(state with { Playback = PlaybackState.WaitingForStations, StationId = null }, "", null);
            Assert(Read("StationText") == "Нет сигнала", "HUD shows loss of reception");
            hud.UpdateReadout(state with { PlayRequested = false, Playback = PlaybackState.Stopped, Mode = SelectionMode.Manual }, "", null);
            Assert(Read("StationText") == "Радио выключено" && Read("ModeText") == "Вручную", "HUD stays useful after Stop");
            Assert(!hud.UpdatePlacement(Environment.ProcessId + 1) && !hud.IsVisible, "HUD hides for another process");
            Assert(hud.UpdatePlacement(Environment.ProcessId) && hud.IsVisible && HudForeground() == actualForeground, "HUD returns without activating");
            foreground = IntPtr.Zero;
            Assert(!hud.UpdatePlacement(Environment.ProcessId) && !hud.IsVisible, "HUD hides when the game loses focus");
            foreground = gameHandle;
            Assert(hud.UpdatePlacement(Environment.ProcessId), "HUD returns when the game regains focus");
            game.WindowState = WindowState.Minimized;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert(!hud.UpdatePlacement(Environment.ProcessId) && !hud.IsVisible, "HUD hides when the game is minimized");
        } finally {
            hud.Close();
            game.Close();
        }
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct HudPoint(int X, int Y);
    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")] private static extern IntPtr HudForeground();
    [DllImport("user32.dll", EntryPoint = "WindowFromPoint")] private static extern IntPtr HudWindowFromPoint(HudPoint point);
}
