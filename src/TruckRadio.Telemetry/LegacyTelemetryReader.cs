using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using TruckRadio.Application;

namespace TruckRadio.Telemetry;

public enum LegacyReadStatus { Diagnostic, Missing, Busy, ShortFrame, UnsupportedLayout, UnsupportedGame, InvalidPayload, AccessDenied, IoError }
public sealed record LegacySnapshot(bool Active, bool Paused, ulong Timestamp, double TruckX, double TruckZ)
{
    public bool GameVersionVerified => false;
    public bool AtomicSnapshotVerified => false;
    public bool AutomaticSelectionAllowed => false;
}
public sealed record LegacyReadResult(LegacyReadStatus Status, LegacySnapshot? Snapshot = null)
{
    public bool ReadOnlyView => true;
    // The legacy format has no seqlock and cannot establish ETS2 1.61 identity.
    public RadioEvent ToApplicationEvent() => new SourceUnavailable(Status == LegacyReadStatus.Missing
        ? ConnectionState.Disconnected : ConnectionState.Incompatible);
}

/// <summary>Explicit opt-in diagnostic reader for Local Radio revision 12 only. Never feeds Auto.</summary>
public sealed class LegacyTelemetryReader(string mappingName)
{
    public const int MapSize = 32768;
    private readonly string name = !string.IsNullOrWhiteSpace(mappingName) ? mappingName
        : throw new ArgumentException("An explicit mapping name is required", nameof(mappingName));

    public LegacyReadResult Read()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException("Windows x64 required");
        try
        {
            using var mapping = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
            using var view = mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            if (view.Capacity < MapSize) return new(LegacyReadStatus.ShortFrame);
            if (view.Capacity != MapSize) return new(LegacyReadStatus.UnsupportedLayout);
            var first = new byte[MapSize]; var second = new byte[MapSize];
            view.ReadArray(0, first, 0, MapSize);
            Thread.MemoryBarrier();
            view.ReadArray(0, second, 0, MapSize);
            if (!first.AsSpan().SequenceEqual(second)) return new(LegacyReadStatus.Busy);
            return Decode(first);
        }
        catch (FileNotFoundException) { return new(LegacyReadStatus.Missing); }
        catch (UnauthorizedAccessException) { return new(LegacyReadStatus.AccessDenied); }
        catch (IOException) { return new(LegacyReadStatus.IoError); }
    }

    public static LegacyReadResult Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length != MapSize) return new(LegacyReadStatus.ShortFrame);
        if (BinaryPrimitives.ReadUInt32LittleEndian(data[40..]) != 12) return new(LegacyReadStatus.UnsupportedLayout);
        if (BinaryPrimitives.ReadUInt32LittleEndian(data[52..]) != 1) return new(LegacyReadStatus.UnsupportedGame);
        double x = BinaryPrimitives.ReadDoubleLittleEndian(data[2200..]), z = BinaryPrimitives.ReadDoubleLittleEndian(data[2216..]);
        if (data[0] > 1 || data[4] > 1 || !double.IsFinite(x) || !double.IsFinite(z) || !double.IsFinite(x*x+z*z))
            return new(LegacyReadStatus.InvalidPayload);
        return new(LegacyReadStatus.Diagnostic, new(data[0] != 0, data[4] != 0,
            BinaryPrimitives.ReadUInt64LittleEndian(data[8..]), x, z));
    }
}
