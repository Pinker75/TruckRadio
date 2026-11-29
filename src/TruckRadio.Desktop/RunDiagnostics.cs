using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using TruckRadio.Audio;

namespace TruckRadio.Desktop;

/// <summary>Opt-in local startup diagnostics. No handler suppresses an exception.</summary>
public static class RunDiagnostics
{
    private static readonly object gate = new();
    private static string? logPath;
    private static string? logRoot;
    private static long order;
    public static string? DirectoryPath { get; private set; }
    public static bool Active => logPath is not null;
    public static bool AudioBlocked => Active && Environment.GetEnvironmentVariable("TRUCKRADIO_STARTUP_ONLY") == "1";
    public static void Install(Dispatcher dispatcher)
    {
        if (Active) return;
        var requested = Environment.GetEnvironmentVariable("TRUCKRADIO_DIAGNOSTIC_DIR");
        if (string.IsNullOrWhiteSpace(requested)) return;
        var path = Path.GetFullPath(requested);
        var allowed = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "lab/stage4c-crash/runs")) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(allowed, StringComparison.OrdinalIgnoreCase) || !System.IO.Directory.Exists(path))
            throw new InvalidOperationException("Diagnostic directory must be a prepared project run directory");
        logRoot = allowed.TrimEnd(Path.DirectorySeparatorChar);
        logPath = Path.Combine(path, "events.jsonl");
        if (File.Exists(logPath)) throw new IOException("Diagnostic log already exists");
        DirectoryPath = path;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Record("unhandled-domain", e.ExceptionObject as Exception);
        dispatcher.UnhandledException += (_, e) => { Record("unhandled-dispatcher", e.Exception); e.Handled = false; };
        TaskScheduler.UnobservedTaskException += (_, e) => Record("unobserved-task", e.Exception);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Record("process-exit", details: Environment.ExitCode.ToString());
        Record("diagnostics-installed", details: $"runtime={Environment.Version};x64={Environment.Is64BitProcess}");
    }
    public static void Record(string kind, Exception? exception = null, string? details = null)
    {
        lock (gate) {
            if (logPath is null) return;
            BoundedLog.Append(logRoot!, logPath, JsonSerializer.Serialize(new {
                order = ++order, at = DateTimeOffset.UtcNow, pid = Environment.ProcessId,
                thread = Environment.CurrentManagedThreadId, kind, exceptionType = exception?.GetType().FullName,
                failure = exception is null ? null : AudioFailure.Capture(0, "startup-diagnostic", exception),
                // Only application-generated details are admitted; never persist caller exception text.
                details = kind is "diagnostics-installed" or "process-exit" or "catalog-ready" ? details : null
            }), diagnostic: true);
        }
    }
    public static void WriteNewResult(object result)
    {
        if (DirectoryPath is null) throw new InvalidOperationException("Startup diagnostic not installed");
        using var stream = new FileStream(Path.Combine(DirectoryPath, "scenario-result.json"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        JsonSerializer.Serialize(stream, result, new JsonSerializerOptions { WriteIndented = true });
    }
}
