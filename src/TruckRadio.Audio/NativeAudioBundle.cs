using System.Security.Cryptography;
using System.Text.Json;
using LibVLCSharp.Shared;

namespace TruckRadio.Audio;

internal static class NativeAudioBundle
{
    private static readonly object gate=new();
    private static string? initialized;
    // Explicit decoder/callback subset: no HTTP, file-access or playlist modules.
    private static readonly HashSet<string> expected=new(StringComparer.Ordinal) {
        "libvlc.dll","libvlccore.dll","plugins/access/libimem_plugin.dll",
        "plugins/demux/libes_plugin.dll","plugins/demux/libmp4_plugin.dll","plugins/demux/libts_plugin.dll",
        "plugins/codec/libavcodec_plugin.dll","plugins/codec/libmpg123_plugin.dll",
        "plugins/packetizer/libpacketizer_mpeg4audio_plugin.dll","plugins/packetizer/libpacketizer_mpegaudio_plugin.dll",
        "plugins/audio_output/libamem_plugin.dll","plugins/audio_filter/libaudio_format_plugin.dll",
        "plugins/audio_filter/libugly_resampler_plugin.dll","plugins/stream_filter/libprefetch_plugin.dll",
        "plugins/stream_filter/libskiptags_plugin.dll"
    };
    public static void Initialize(string directory,string manifest)
    {
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)throw new PlatformNotSupportedException("Windows x64 required");
        if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VLC_PLUGIN_PATH")))
            throw new InvalidOperationException("External VLC plugin paths are not supported");
        directory=Path.GetFullPath(directory);
        var actual=Directory.GetFiles(directory,"*.dll",SearchOption.AllDirectories)
            .Select(p=>Path.GetRelativePath(directory,p).Replace('\\','/')).ToHashSet(StringComparer.Ordinal);
        if(!actual.SetEquals(expected))throw new InvalidDataException("Unexpected native audio bundle");
        using var document=JsonDocument.Parse(File.ReadAllBytes(manifest));
        var rows=document.RootElement.EnumerateArray().ToArray();
        if(rows.Length!=expected.Count||!rows.Select(r=>r.GetProperty("path").GetString()!).ToHashSet(StringComparer.Ordinal).SetEquals(expected))
            throw new InvalidDataException("Native manifest mismatch");
        foreach(var row in rows) {
            var path=Path.Combine(directory,row.GetProperty("path").GetString()!);
            using var stream=File.OpenRead(path);
            if(Convert.ToHexStringLower(SHA256.HashData(stream))!=row.GetProperty("sha256").GetString())
                throw new InvalidDataException("Native hash mismatch");
        }
        lock(gate) {
            if(initialized is not null&&!string.Equals(initialized,directory,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("One verified native bundle per process");
            if(initialized is null) { Core.Initialize(directory);initialized=directory; }
        }
    }
}
