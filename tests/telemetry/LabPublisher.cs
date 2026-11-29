using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using TruckRadio.Telemetry;

// Artificial test publisher only. No production writer API or game plugin is added in stage 3B.
sealed class LabPublisher : IDisposable
{
    private readonly MemoryMappedFile mapping;
    private readonly MemoryMappedViewAccessor view;
    public TelemetryEndpoint Endpoint { get; }
    public LabPublisher(TelemetryEndpoint endpoint, int capacity = TelemetryProtocol.Size)
    {
        if (!endpoint.Laboratory || endpoint.WriterPid != Environment.ProcessId) throw new ArgumentException("Only own laboratory endpoint allowed");
        Endpoint = endpoint;
        mapping = MemoryMappedFile.CreateNew(endpoint.MappingName, capacity, MemoryMappedFileAccess.ReadWrite);
        view = mapping.CreateViewAccessor(0, capacity, MemoryMappedFileAccess.ReadWrite);
    }
    public static byte[] Encode(TelemetryEndpoint endpoint, long sample = 1, double? x = null, double? z = null,
        uint flags = 5, long load = 0, long teleport = 0, long? heartbeat = null)
    {
        var b = new byte[TelemetryProtocol.Size];
        BinaryPrimitives.WriteUInt32LittleEndian(b, TelemetryProtocol.Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(6), TelemetryProtocol.Size);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(12), (uint)endpoint.WriterPid);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(16), checked(sample * 2));
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(24), heartbeat ?? checked(sample * 3));
        if (!endpoint.Session.TryWriteBytes(b.AsSpan(32, 16), bigEndian: true, out var written) || written != 16) throw new Exception("GUID encoding");
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(48), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(50), 61);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(52), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(54), 9);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(56), flags);
        BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(64), x ?? sample);
        BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(72), z ?? -sample);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(80), load);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(88), teleport);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(120), TelemetryProtocol.EndMarker);
        return b;
    }

    public void Publish(byte[] bytes, bool yieldBetweenHalves = false)
    {
        if (bytes.Length != TelemetryProtocol.Size) throw new ArgumentException("Fixed v1 frame required");
        var even = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(16));
        SetSequence(checked(even - 1)); // full fence before payload mutation
        view.WriteArray(0, bytes, 0, 16);
        view.WriteArray(24, bytes, 24, 40);
        if (yieldBetweenHalves) Thread.Yield();
        view.WriteArray(64, bytes, 64, bytes.Length - 64);
        SetSequence(even); // full fence publishes completed payload
    }
    public void Publish(long sample, double? x = null, double? z = null, uint flags = 5, long load = 0, long teleport = 0)
        => Publish(Encode(Endpoint, sample, x, z, flags, load, teleport));
    public void Raw(byte[] bytes) => view.WriteArray(0, bytes, 0, bytes.Length);
    public void InterruptPublication() { SetSequence(3); view.Write(64, 99999.0); }
    public byte[] Snapshot() { var b = new byte[view.Capacity]; view.ReadArray(0, b, 0, b.Length); return b; }
    public unsafe void SetSequence(long value)
    {
        byte* pointer = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        try { Interlocked.Exchange(ref *(long*)(pointer + view.PointerOffset + TelemetryProtocol.SequenceOffset), value); }
        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }
    public void Dispose() { view.Dispose(); mapping.Dispose(); }
}
