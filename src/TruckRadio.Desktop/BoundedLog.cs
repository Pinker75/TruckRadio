using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace TruckRadio.Desktop;

// Two independent stores (audio and opt-in startup diagnostics), at most 10 MiB each.
internal static class BoundedLog
{
    internal const long StoreLimit = 10 * 1024 * 1024;
    internal const long FileLimit = 1024 * 1024;
    internal static bool Append(string folder, string path, string line, bool diagnostic = false,
        long storeLimit = StoreLimit, long fileLimit = FileLimit)
    {
        folder = Path.GetFullPath(folder); path = Path.GetFullPath(path);
        if (!path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        if (bytes.Length > 16 * 1024 || bytes.Length > fileLimit || bytes.Length > storeLimit) return false;
        using var mutex = new Mutex(false, "Local\\TruckRadio.Log." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToUpperInvariant()))));
        bool held = false;
        try {
            try { held = mutex.WaitOne(250); } catch (AbandonedMutexException) { held = true; }
            if (!held) return false;
            Directory.CreateDirectory(folder);
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
            // Never follow a directory junction while looking for old logs.
            for (var parent = new DirectoryInfo(Path.GetDirectoryName(path)!); parent is not null; parent = parent.Parent) {
                if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            }
            var options = new EnumerationOptions { RecurseSubdirectories = diagnostic, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            var files = new DirectoryInfo(folder).EnumerateFiles(diagnostic ? "events.jsonl" : "audio-*.jsonl", options).ToArray();
            long total = files.Sum(f => f.Length);
            long current = File.Exists(path) ? new FileInfo(path).Length : 0;
            if (current + bytes.Length > fileLimit) return false;
            foreach (var file in files.OrderBy(f => f.LastWriteTimeUtc).ThenBy(f => f.FullName, StringComparer.OrdinalIgnoreCase)) {
                if (total + bytes.Length <= storeLimit) break;
                if (string.Equals(file.FullName, path, StringComparison.OrdinalIgnoreCase)) continue;
                try { long size = file.Length; file.Delete(); total -= size; }
                catch (IOException) { } // A log owned by another active process can remain locked.
                catch (UnauthorizedAccessException) { }
            }
            if (total + bytes.Length > storeLimit) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            stream.Write(bytes);
            return true;
        } catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        finally { if (held) mutex.ReleaseMutex(); }
    }
}
