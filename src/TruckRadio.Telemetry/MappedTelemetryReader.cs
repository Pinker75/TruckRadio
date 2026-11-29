using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using TruckRadio.Application;

namespace TruckRadio.Telemetry;

/// <summary>Explicit endpoint, read-only OpenExisting. Never creates a source or writes an acknowledgement.</summary>
public sealed class MappedTelemetryReader
{
    private readonly object gate = new();
    private readonly TelemetryEndpoint endpoint;
    private byte[]? previous;
    private DecodedTelemetry? last;
    public MappedTelemetryReader(TelemetryEndpoint endpoint)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64 || !BitConverter.IsLittleEndian)
            throw new PlatformNotSupportedException("Telemetry v1 requires little-endian Windows x64");
        this.endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
    }

    public TelemetryReadResult Read()
    {
        lock (gate)
        {
            try
            {
                using var mapping = MemoryMappedFile.OpenExisting(endpoint.MappingName, MemoryMappedFileRights.Read);
                using var view = mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
                if (view.Capacity < TelemetryProtocol.Size) return new(TelemetryReadStatus.ShortFrame);
                var bytes = new byte[TelemetryProtocol.Size];
                // Bounded retry: a dead writer left odd must never spin forever.
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    if (!TryCopy(view, bytes)) continue;
                    var status = TelemetryProtocol.Decode(bytes, endpoint, out var decoded);
                    if (decoded is null) return new(status, ReadOnlyView: !view.CanWrite);
                    if (last is not null)
                    {
                        var f = decoded.Frame; var old = last.Frame;
                        if (f.Sequence == old.Sequence && previous!.AsSpan().SequenceEqual(bytes))
                            return new(last.Stopped ? TelemetryReadStatus.Stopped : TelemetryReadStatus.Duplicate,
                                last.Stopped ? null : old with { PositionEvent = PositionEvent.None }, !view.CanWrite,
                                last.LoadCounter, last.TeleportCounter);
                        if (last.Stopped || f.Sequence <= old.Sequence || f.Heartbeat <= old.Heartbeat ||
                            decoded.LoadCounter < last.LoadCounter || decoded.TeleportCounter < last.TeleportCounter)
                            return new(TelemetryReadStatus.NonMonotonic, ReadOnlyView: !view.CanWrite);
                    }
                    var positionEvent = decoded.LoadCounter > (last?.LoadCounter ?? 0) ? PositionEvent.Load :
                        decoded.TeleportCounter > (last?.TeleportCounter ?? 0) ? PositionEvent.Teleport : PositionEvent.None;
                    last = decoded; previous = bytes;
                    return new(status, decoded.Stopped ? null : decoded.Frame with { PositionEvent = positionEvent }, !view.CanWrite,
                        decoded.LoadCounter, decoded.TeleportCounter);
                }
                return new(TelemetryReadStatus.Busy, ReadOnlyView: !view.CanWrite);
            }
            catch (FileNotFoundException) { return new(TelemetryReadStatus.Missing); }
            catch (UnauthorizedAccessException) { return new(TelemetryReadStatus.AccessDenied); }
            catch (IOException) { return new(TelemetryReadStatus.IoError); }
        }
    }

    private static unsafe bool TryCopy(MemoryMappedViewAccessor view, byte[] bytes)
    {
        byte* pointer = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        try
        {
            pointer += view.PointerOffset;
            ref long sequence = ref *(long*)(pointer + TelemetryProtocol.SequenceOffset);
            var first = Volatile.Read(ref sequence); // Aligned x64 load; no read-modify-write on a read-only page.
            if (first <= 0 || (first & 1) != 0) return false;
            Thread.MemoryBarrier();
            new ReadOnlySpan<byte>(pointer, TelemetryProtocol.Size).CopyTo(bytes);
            Thread.MemoryBarrier();
            var second = Volatile.Read(ref sequence);
            return first == second && BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(TelemetryProtocol.SequenceOffset)) == first;
        }
        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }
}
