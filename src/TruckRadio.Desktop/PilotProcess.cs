using System.Diagnostics;
using System.IO;

namespace TruckRadio.Desktop;

// Bind to the selected installation and the lifetime of its current process.
internal sealed class PilotProcess
{
    internal static readonly string Exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        "Steam","steamapps","common","Euro Truck Simulator 2","bin","win_x64","eurotrucks2.exe");
    readonly int pid;
    readonly long started;
    internal DateTime StartedUtc=>new(started,DateTimeKind.Utc);
    internal PilotProcess(int pid,string? executable=null)
    {
        executable=Path.GetFullPath(executable??Exe);
        using var process=Process.GetProcessById(pid);
        if(process.HasExited||!string.Equals(process.MainModule?.FileName,executable,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Процесс ETS2 относится к другой установке игры.");
        GameExecutable.Validate(executable);
        this.pid=pid;started=process.StartTime.ToUniversalTime().Ticks;
    }
    internal bool Available()
    {
        try {using var process=Process.GetProcessById(pid);return !process.HasExited&&process.StartTime.ToUniversalTime().Ticks==started;}
        catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
    }
}
