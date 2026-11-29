using System.Diagnostics;
using System.Text.Json;
using TruckRadio.Telemetry;

static class WriterProcess
{
    public static void Run(string[] args)
    {
        var session = Guid.Parse(args[1]);
        var endpoint = new TelemetryEndpoint(Environment.ProcessId, session, laboratory: true);
        using var publisher = new LabPublisher(endpoint);
        Console.WriteLine(JsonSerializer.Serialize(new { pid = Environment.ProcessId, session, mappingName = endpoint.MappingName }));
        if (Console.ReadLine() != "GO") throw new Exception("Expected GO");
        if (args.Length == 3 && args[2] == "interrupt")
        {
            publisher.Publish(1); publisher.InterruptPublication(); Console.WriteLine("ODD");
            _ = Console.ReadLine(); return;
        }
        var watch = Stopwatch.StartNew();
        // An initial handshake ensures genuine process overlap; not 100k updates followed by a single final read.
        publisher.Publish(1);
        Console.WriteLine("FIRST");
        if (Console.ReadLine() != "SEEN") throw new Exception("Expected first read acknowledgement");
        for (var n = 2; n <= 100_000; n++)
        {
            var bytes = LabPublisher.Encode(endpoint, n, flags: (uint)(1 | (n % 2 == 0 ? 2 : 0) | (n % 3 != 0 ? 4 : 0)), load: n / 10000, teleport: n / 15000);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(52), (ushort)(n % 17));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(54), (ushort)(n % 13));
            publisher.Publish(bytes, yieldBetweenHalves: true);
        }
        Console.WriteLine(JsonSerializer.Serialize(new { completed = 100_000, elapsedMilliseconds = watch.ElapsedMilliseconds }));
        // Hold the final mapping until the parent has read it; no sleeps or files for synchronization.
        if (Console.ReadLine() != "CLOSE") throw new Exception("Expected CLOSE");
    }
}
