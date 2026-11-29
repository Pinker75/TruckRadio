using System.Buffers.Binary;
using TruckRadio.Application;

namespace TruckRadio.Telemetry;

public sealed record TelemetryEndpoint
{
    public int WriterPid { get; }
    public Guid Session { get; }
    public bool Laboratory { get; }
    public string MappingName => $@"Local\TruckRadio.{(Laboratory ? "Lab" : "Telemetry")}.v1.ets2.{WriterPid}.{Session:N}";
    public TelemetryEndpoint(int writerPid, Guid session, bool laboratory = false)
    {
        if (writerPid <= 0 || session == Guid.Empty) throw new ArgumentException("Explicit PID and nonempty session required");
        WriterPid = writerPid; Session = session; Laboratory = laboratory;
    }
}

public enum TelemetryReadStatus
{
    Accepted, Duplicate, Missing, Busy, ShortFrame, BadMagic, UnsupportedVersion, UnsupportedGame,
    InvalidPayload, IdentityMismatch, NonMonotonic, Stopped, AccessDenied, IoError
}

public sealed record TelemetryReadResult(TelemetryReadStatus Status, TelemetryFrame? Frame = null,
    bool ReadOnlyView = true, long? LoadCounter = null, long? TeleportCounter = null);

public sealed record DecodedTelemetry(TelemetryFrame Frame, long LoadCounter, long TeleportCounter, bool Stopped);

/// <summary>Fixed little-endian 128-byte v1 format. See TELEMETRY_PROTOCOL.md.</summary>
public static class TelemetryProtocol
{
    public const int Size = 128;
    public const int SequenceOffset = 16;
    public const uint Magic = 0x31525254; // ASCII TRR1
    public const ulong EndMarker = 0x31444e4552525455;

    public static TelemetryReadStatus Decode(ReadOnlySpan<byte> bytes, TelemetryEndpoint endpoint, out DecodedTelemetry? decoded)
    {
        decoded = null;
        if (bytes.Length != Size) return TelemetryReadStatus.ShortFrame;
        if (BinaryPrimitives.ReadUInt32LittleEndian(bytes) != Magic) return TelemetryReadStatus.BadMagic;
        if (BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]) != 1 || BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]) != Size)
            return TelemetryReadStatus.UnsupportedVersion;
        if (BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]) != 1) return TelemetryReadStatus.UnsupportedGame;
        if (BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..]) != (uint)endpoint.WriterPid || new Guid(bytes.Slice(32, 16), bigEndian: true) != endpoint.Session)
            return TelemetryReadStatus.IdentityMismatch;
        var sequence = BinaryPrimitives.ReadInt64LittleEndian(bytes[16..]);
        if (sequence <= 0 || (sequence & 1) != 0) return TelemetryReadStatus.Busy;
        var heartbeat = BinaryPrimitives.ReadInt64LittleEndian(bytes[24..]);
        var major = BinaryPrimitives.ReadUInt16LittleEndian(bytes[48..]);
        var minor = BinaryPrimitives.ReadUInt16LittleEndian(bytes[50..]);
        var patch = BinaryPrimitives.ReadUInt16LittleEndian(bytes[52..]);
        var build = BinaryPrimitives.ReadUInt16LittleEndian(bytes[54..]);
        if (!GameCompatibility.IsCandidate(new Version(major, minor, patch, build))) return TelemetryReadStatus.UnsupportedVersion;
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(bytes[56..]);
        var x = BinaryPrimitives.ReadDoubleLittleEndian(bytes[64..]);
        var z = BinaryPrimitives.ReadDoubleLittleEndian(bytes[72..]);
        var load = BinaryPrimitives.ReadInt64LittleEndian(bytes[80..]);
        var teleport = BinaryPrimitives.ReadInt64LittleEndian(bytes[88..]);
        if (heartbeat < 0 || load < 0 || teleport < 0 || (flags & ~15u) != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[60..]) != 0 ||
            bytes.Slice(96, 24).IndexOfAnyExcept((byte)0) >= 0 ||
            BinaryPrimitives.ReadUInt64LittleEndian(bytes[120..]) != EndMarker ||
            !double.IsFinite(x) || !double.IsFinite(z) || !double.IsFinite(x * x + z * z) ||
            ((flags & 8) != 0 && (flags & 5) != 0)) return TelemetryReadStatus.InvalidPayload;
        var frame = new TelemetryFrame("ets2", $"{major}.{minor}.{patch}.{build}", 1, endpoint.MappingName,
            endpoint.Session.ToString("N"), sequence, heartbeat, (flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0, x, z);
        decoded = new(frame, load, teleport, (flags & 8) != 0);
        return decoded.Stopped ? TelemetryReadStatus.Stopped : TelemetryReadStatus.Accepted;
    }
}
