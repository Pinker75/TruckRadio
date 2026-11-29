using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace TruckRadio.Desktop;

/// <summary>Common themed chrome; moving/fitting a window never activates another application.</summary>
public class PlayerWindow:Window
{
    public PlayerWindow()
    {
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand,(_,_)=>SystemCommands.CloseWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand,(_,_)=>SystemCommands.MinimizeWindow(this)));
        Loaded+=(_,_)=>FitToWorkArea();
    }
    internal void FitToWorkArea()
    {
        if(WindowState==WindowState.Minimized)return;
        var handle=new WindowInteropHelper(this).Handle;if(handle==IntPtr.Zero)return;
        var bounds=DesktopEnvironment.WindowRect(handle);var areas=DesktopEnvironment.WorkAreas();
        if(bounds is not {} rectangle||areas.Length==0)return;
        var fit=DesktopEnvironment.Fit(rectangle,areas);
        if(fit!=rectangle) {
            double scale=DesktopEnvironment.Dpi(handle)/96.0;
            MinWidth=Math.Min(MinWidth,fit.Width/scale);MinHeight=Math.Min(MinHeight,fit.Height/scale);
            DesktopEnvironment.MoveWithoutActivation(handle,fit);
        }
    }
}
