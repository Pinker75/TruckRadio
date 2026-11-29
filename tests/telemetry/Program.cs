using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Text.Json;
using System.Text.Json.Serialization;
using TruckRadio.Application;
using TruckRadio.Domain;
using TruckRadio.Telemetry;

if (args.Length > 0 && args[0] == "--writer")
{
    try { WriterProcess.Run(args); } catch (Exception error) { Console.Error.WriteLine(error); Environment.ExitCode = 1; }
    return;
}
if (args.Length is < 1 or > 2) throw new ArgumentException("Pass workspace root and optional evidence directory");
var root = Path.GetFullPath(args[0]); var lab = args.Length == 2 ? Path.GetFullPath(args[1]) : Path.Combine(root, "lab/stage3b");
if (!lab.StartsWith(Path.Combine(root, "lab") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("Evidence must remain under workspace/lab");
Directory.CreateDirectory(lab);
var checks = new List<object>(); var evidence = new List<object>();
try
{
void Check(string name, Action action) { action(); checks.Add(new { name, passed = true }); Console.WriteLine("PASS " + name); }

Check("01-independent-python-binary-fixtures", () =>
{
    var endpoint = new TelemetryEndpoint(4242, Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"), true);
    foreach (var (name, expected) in new[] { ("valid", TelemetryReadStatus.Accepted), ("origin", TelemetryReadStatus.Accepted),
        ("paused", TelemetryReadStatus.Accepted), ("stopped", TelemetryReadStatus.Stopped), ("truncated", TelemetryReadStatus.ShortFrame) })
    {
        var bytes = File.ReadAllBytes(Path.Combine(lab, "fixtures", name + ".bin"));
        var status = TelemetryProtocol.Decode(bytes, endpoint, out var decoded);
        Assert(status == expected, name + " parser status");
        if (name == "valid")
        {
            Assert(decoded!.Frame.X == 123.25 && decoded.Frame.Z == -456.5 && decoded.Frame.Heartbeat == 3 && decoded.Frame.Sequence == 2, "independent offsets");
            Assert(bytes.SequenceEqual(LabPublisher.Encode(endpoint, x: 123.25, z: -456.5)), "C# writer agrees with independent fixture");
        }
        if (name == "origin") Assert(decoded!.Frame.X == 0 && decoded.Frame.Z == 0, "valid origin");
        if (name == "paused") Assert(decoded!.Frame.Paused, "paused flag");
    }
});
Check("02-malformed-binary-fields-rejected", () =>
{
    var endpoint = Endpoint();
    var mutations = new (string Name, Action<byte[]> Mutate)[] {
        ("magic", b => b[0] ^= 1), ("protocol", b => b[4] = 2), ("size", b => b[6] = 64),
        ("ats", b => b[8] = 2), ("pid", b => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(12), endpoint.WriterPid + 1)),
        ("session", b => b[32] ^= 1), ("zero-sequence", b => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(16), 0)),
        ("odd-sequence", b => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(16), 3)),
        ("negative-heartbeat", b => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(24), -1)),
        ("game-version", b => b[50] = 13), ("unknown-flags", b => b[56] = 64), ("reserved-header", b => b[60] = 1),
        ("nan", b => BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(64), double.NaN)),
        ("infinity", b => BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(72), double.PositiveInfinity)),
        ("overflow-position", b => BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(64), double.MaxValue)),
        ("negative-load", b => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(80), -1)),
        ("negative-teleport", b => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(88), -1)),
        ("reserved-tail", b => b[110] = 1), ("missing-end-marker", b => b[120] = 0),
        ("active-shutdown", b => b[56] = 13) };
    foreach (var mutation in mutations)
    {
        var bytes = LabPublisher.Encode(endpoint); mutation.Mutate(bytes);
        var status = TelemetryProtocol.Decode(bytes, endpoint, out var decoded);
        Assert(status != TelemetryReadStatus.Accepted && decoded is null, mutation.Name + " rejected without partial frame");
        evidence.Add(new { malformed = mutation.Name, status });
    }
});
Check("03-missing-mapping-never-created-manual-startup", () =>
{
    var endpoint = Endpoint(); var source = new MappedTelemetrySource(endpoint); var c = Coordinator();
    for (var i = 0; i < 100; i++)
    {
        var poll = source.Poll(); Assert(poll.ReadResult.Status == TelemetryReadStatus.Missing, "no invented mapping");
        c.Dispatch(i * 250, poll.Event);
    }
    Assert(!Exists(endpoint) && c.State.Connection == ConnectionState.Disconnected && c.State.Mode == SelectionMode.Manual && !c.State.PlayRequested && c.DrainActions().Count == 0,
        "missing source does not create session or Auto command");
});
Check("04-zero-initialized-mapping-is-not-session", () =>
{
    var endpoint = Endpoint(); using var writer = new LabPublisher(endpoint);
    Assert(new MappedTelemetryReader(endpoint).Read().Status == TelemetryReadStatus.Busy, "zero publication is incomplete");
});
Check("05-read-only-view-and-no-reader-writes", () =>
{
    var endpoint = Endpoint(); using var writer = new LabPublisher(endpoint); writer.Publish(1);
    var before = writer.Snapshot(); var reader = new MappedTelemetryReader(endpoint);
    var result = reader.Read(); Assert(result.Status == TelemetryReadStatus.Accepted && result.ReadOnlyView, "read-only accepted");
    for (var i = 0; i < 1000; i++) Assert(reader.Read().Status == TelemetryReadStatus.Duplicate, "coherent duplicate");
    Assert(before.SequenceEqual(writer.Snapshot()), "reader leaves all bytes unchanged");
    using var map = MemoryMappedFile.OpenExisting(endpoint.MappingName, MemoryMappedFileRights.Read);
    var denied = false;
    try { using var view = map.CreateViewAccessor(0, 128, MemoryMappedFileAccess.ReadWrite); }
    catch (UnauthorizedAccessException) { denied = true; }
    Assert(denied, "read handle cannot create writable view");
});
Check("06-odd-partial-write-bounded-and-recoverable", () =>
{
    var endpoint = Endpoint(); using var writer = new LabPublisher(endpoint); writer.Publish(1); writer.InterruptPublication();
    var reader = new MappedTelemetryReader(endpoint); var watch = Stopwatch.StartNew();
    var result = reader.Read(); watch.Stop(); Assert(result.Status == TelemetryReadStatus.Busy && result.Frame is null, "odd cannot be consumed");
    writer.Publish(2); Assert(reader.Read().Status == TelemetryReadStatus.Accepted, "next completed frame accepted");
    evidence.Add(new { interruptedReadMilliseconds = watch.Elapsed.TotalMilliseconds });
});
Check("07-short-physical-mapping-rejected", () =>
{
    var endpoint = Endpoint(); using var writer = new LabPublisher(endpoint, 64); writer.Raw(LabPublisher.Encode(endpoint)[..64]);
    var result = new MappedTelemetryReader(endpoint).Read();
    Assert(result.Frame is null && result.Status is TelemetryReadStatus.ShortFrame or TelemetryReadStatus.InvalidPayload or TelemetryReadStatus.IoError, "short mapping cannot yield coordinates");
    evidence.Add(new { physicalShortMapping = result.Status });
});
Check("08-unknown-map-header-no-frame", () =>
{
    var endpoint = Endpoint(); using var writer = new LabPublisher(endpoint); var bytes = LabPublisher.Encode(endpoint); bytes[4] = 2; writer.Publish(bytes);
    var source = new MappedTelemetrySource(endpoint); var poll = source.Poll(); var c = Coordinator(); c.Dispatch(0, poll.Event);
    Assert(poll.ReadResult.Status == TelemetryReadStatus.UnsupportedVersion && c.State.Connection == ConnectionState.Incompatible && poll.ReadResult.Frame is null, "no misparsed version");
});
Check("game-version-policy-preserves-wire-validation", () =>
{
    var endpoint=Endpoint();
    foreach(var (major,minor,accepted) in new[]{(1,14,true),(1,60,true),(1,62,true),(1,99,true),(1,13,false),(2,0,false)})
    {
        var bytes=LabPublisher.Encode(endpoint);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(48),(ushort)major);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(50),(ushort)minor);
        var status=TelemetryProtocol.Decode(bytes,endpoint,out var decoded);
        Assert(accepted ? status==TelemetryReadStatus.Accepted&&decoded!.Frame.GameVersion==$"{major}.{minor}.1.9"
            : status==TelemetryReadStatus.UnsupportedVersion&&decoded is null,"game version policy");
        bytes[4]=2;
        Assert(TelemetryProtocol.Decode(bytes,endpoint,out decoded)==TelemetryReadStatus.UnsupportedVersion&&decoded is null,
            "a compatible game version cannot authorize an unknown wire format");
    }
});
Check("09-sequence-heartbeat-and-event-counter-regressions", () =>
{
    var endpoint = Endpoint(); using var writer = new LabPublisher(endpoint); var reader = new MappedTelemetryReader(endpoint);
    writer.Publish(3, load: 2, teleport: 2); Assert(reader.Read().Status == TelemetryReadStatus.Accepted, "baseline");
    foreach (var bytes in new[] { LabPublisher.Encode(endpoint, 2, load: 2, teleport: 2),
        LabPublisher.Encode(endpoint, 4, heartbeat: 9, load: 2, teleport: 2), LabPublisher.Encode(endpoint, 4, load: 1, teleport: 2),
        LabPublisher.Encode(endpoint, 4, load: 2, teleport: 1) })
    {
        writer.Publish(bytes); Assert(reader.Read().Status == TelemetryReadStatus.NonMonotonic, "old metadata rejected");
    }
    writer.Publish(5, load: 2, teleport: 2); Assert(reader.Read().Status == TelemetryReadStatus.Accepted, "bad frames do not poison last accepted watermark");
});
Check("10-reused-sequence-with-mutated-payload-rejected", () =>
{
    var endpoint = Endpoint(); using var writer = new LabPublisher(endpoint); var reader = new MappedTelemetryReader(endpoint);
    writer.Publish(1); reader.Read(); writer.Publish(1, x: 999);
    Assert(reader.Read().Status == TelemetryReadStatus.NonMonotonic, "sequence reuse is not a harmless duplicate");
});
Check("11-persistent-event-counters-emit-once-and-survive-skipped-frame", () =>
{
    var endpoint = Endpoint(); using var writer = new LabPublisher(endpoint); var reader = new MappedTelemetryReader(endpoint);
    writer.Publish(1); reader.Read(); writer.Publish(2, load: 1); writer.Publish(3, load: 1);
    Assert(reader.Read().Frame!.PositionEvent == PositionEvent.Load, "load retained even though event's original frame missed");
    Assert(reader.Read().Frame!.PositionEvent == PositionEvent.None, "duplicate does not re-emit event");
    writer.Publish(4, load: 1); Assert(reader.Read().Frame!.PositionEvent == PositionEvent.None, "persistent counter not a repeated event");
    writer.Publish(5, load: 1, teleport: 1); Assert(reader.Read().Frame!.PositionEvent == PositionEvent.Teleport, "teleport retained");
});
Check("12-real-mmf-to-coordinator-load-gate", () =>
{
    var endpoint = Endpoint(); using var writer = new LabPublisher(endpoint); var source = new MappedTelemetrySource(endpoint);
    var c = Coordinator(); c.Dispatch(0, new SetAuto()); c.Dispatch(0, new Play());
    writer.Publish(1, x: 0, z: 0); c.Dispatch(250, source.Poll().Event); var old = c.State.Generation;
    Assert(c.State.StationId == "a1" && c.State.Connection == ConnectionState.Driving, "valid origin from MMF"); c.DrainActions();
    writer.Publish(2, x: 5000, z: 0, load: 1); c.Dispatch(500, source.Poll().Event); c.Dispatch(500, new AudioFeedback(old, AudioFeedbackKind.Playing));
    Assert(c.State.Playback != PlaybackState.Playing, "old pending play cancelled at load"); c.DrainActions();
    writer.Publish(3, x: 10000, z: 0, load: 1); c.Dispatch(750, source.Poll().Event);
    Assert(c.DrainActions().All(a => a.Kind != AudioActionKind.Play), "second frame no transition");
    writer.Publish(4, x: 10000, z: 0, load: 1); c.Dispatch(1000, source.Poll().Event);
    Assert(c.State.StationId == "b1" && c.DrainActions().Count(a => a.Kind == AudioActionKind.Play) == 1, "third fresh frame transition");
    evidence.Add(new { integration = "MMF-load-to-Auto", final = c.State });
});
Check("13-paused-heartbeat-and-duplicate-staleness", () =>
{
    var endpoint = Endpoint(); using var writer = new LabPublisher(endpoint); var source = new MappedTelemetrySource(endpoint); var c = Coordinator();
    writer.Publish(1, flags: 7); c.Dispatch(0, source.Poll().Event);
    for (var i = 2; i <= 10; i++) { writer.Publish(i, flags: 7); c.Dispatch(i * 250, source.Poll().Event); }
    Assert(c.State.Connection == ConnectionState.Paused, "paused with heartbeat remains paused");
    c.Dispatch(2500 + 3250, source.Poll().Event);
    Assert(c.State.Connection == ConnectionState.Stale, "coherent duplicate never refreshes receive clock");
});
Check("14-shutdown-frame-disconnects-source", () =>
{
    var endpoint = Endpoint(); using var writer = new LabPublisher(endpoint); var source = new MappedTelemetrySource(endpoint); var c = Coordinator();
    writer.Publish(1, flags: 8); var poll = source.Poll(); c.Dispatch(0, poll.Event);
    Assert(poll.ReadResult.Status == TelemetryReadStatus.Stopped && poll.ReadResult.Frame is null && c.State.Connection == ConnectionState.Disconnected, "stopped cannot become driving");
});
Check("15-handles-close-and-no-stale-mapping-retention", () =>
{
    for (var i = 0; i < 100; i++)
    {
        var endpoint = Endpoint(); var reader = new MappedTelemetryReader(endpoint);
        using (var writer = new LabPublisher(endpoint)) { writer.Publish(1); Assert(reader.Read().Status == TelemetryReadStatus.Accepted, "open"); }
        Assert(reader.Read().Status == TelemetryReadStatus.Missing && !Exists(endpoint), "reader did not retain mapping handle");
    }
});
Check("16-two-real-mappings-do-not-mix-sessions", () =>
{
    var first = Endpoint(); var second = Endpoint(); using var a = new LabPublisher(first); using var b = new LabPublisher(second);
    a.Publish(1, x: 0, z: 0); b.Publish(1, x: 10000, z: 0); var ar = new MappedTelemetryReader(first); var br = new MappedTelemetryReader(second);
    var c = Coordinator(); c.Dispatch(0, new SetAuto()); c.Dispatch(0, new Play());
    c.Dispatch(250, new Frames([ar.Read().Frame!, br.Read().Frame!])); Assert(c.State.Connection == ConnectionState.Ambiguous, "no last-source guessing");
    c.Dispatch(250, new SelectSource(second.MappingName));
    for (var i = 2; i <= 4; i++) { a.Publish(i, x: 0, z: 0); b.Publish(i, x: 10000, z: 0); c.Dispatch(i * 250, new Frames([ar.Read().Frame!, br.Read().Frame!])); }
    Assert(c.State.StationId == "b1" && c.State.Connection == ConnectionState.Driving, "explicit mapping selected without blending");
});
Check("17-restart-requires-new-session-and-valid-identity", () =>
{
    var first = Endpoint(); var reader = new MappedTelemetryReader(first);
    using (var writer = new LabPublisher(first)) { writer.Publish(5); Assert(reader.Read().Status == TelemetryReadStatus.Accepted, "first session"); }
    using (var writer = new LabPublisher(first)) { writer.Publish(1); Assert(reader.Read().Status == TelemetryReadStatus.NonMonotonic, "cannot reuse session sequence"); }
    var next = Endpoint(); using var newWriter = new LabPublisher(next); newWriter.Publish(1);
    Assert(reader.Read().Status == TelemetryReadStatus.Missing && new MappedTelemetryReader(next).Read().Status == TelemetryReadStatus.Accepted, "new endpoint fresh identity");
});
Check("18-source-fault-cannot-forge-driving", () =>
{
    var c = Coordinator(); var rejected = false;
    try { c.Dispatch(0, new SourceUnavailable(ConnectionState.Driving)); } catch (ArgumentException) { rejected = true; }
    Assert(rejected && c.State.EventOrder == 0, "bad source fault rejected before state changes");
});
Check("21-busy-publication-does-not-refresh-source-clock", () =>
{
    var endpoint = Endpoint(); using var writer = new LabPublisher(endpoint); var source = new MappedTelemetrySource(endpoint); var c = Coordinator();
    c.Dispatch(0, new SetAuto()); c.Dispatch(0, new Play()); writer.Publish(1, x: 0, z: 0); c.Dispatch(0, source.Poll().Event);
    writer.InterruptPublication();
    for (var i = 1; i <= 13; i++) c.Dispatch(i * 250, source.Poll().Event);
    Assert(c.State.Connection == ConnectionState.Stale && c.DrainActions().Count(a => a.Kind == AudioActionKind.Play) == 1,
        "busy source cannot keep stale telemetry fresh or create another play");
});
Check("22-incompatible-mapping-cancels-pending-auto-play", () =>
{
    var endpoint = Endpoint(); using var writer = new LabPublisher(endpoint); var source = new MappedTelemetrySource(endpoint); var c = Coordinator();
    c.Dispatch(0, new SetAuto()); c.Dispatch(0, new Play()); writer.Publish(1, x: 0, z: 0); c.Dispatch(250, source.Poll().Event);
    var old = c.State.Generation; var bytes = LabPublisher.Encode(endpoint, 2); bytes[8] = 2; writer.Publish(bytes);
    c.Dispatch(500, source.Poll().Event); c.Dispatch(500, new AudioFeedback(old, AudioFeedbackKind.Playing));
    Assert(c.State.Connection == ConnectionState.Incompatible && c.State.Generation != old && c.State.Playback != PlaybackState.Playing,
        "no old callback can revive a source rejected by protocol");
});
Check("23-artificial-writer-refuses-production-endpoint", () =>
{
    var endpoint = new TelemetryEndpoint(Environment.ProcessId, Guid.NewGuid()); var refused = false;
    try { using var writer = new LabPublisher(endpoint); } catch (ArgumentException) { refused = true; }
    Assert(refused && !Exists(endpoint), "test writer cannot create production namespace mapping");
});
Check("24-shutdown-is-terminal-for-one-session", () =>
{
    var endpoint = Endpoint(); using var writer = new LabPublisher(endpoint); var reader = new MappedTelemetryReader(endpoint);
    writer.Publish(1); Assert(reader.Read().Status == TelemetryReadStatus.Accepted, "initial active frame");
    writer.Publish(2, flags: 8); Assert(reader.Read().Status == TelemetryReadStatus.Stopped, "explicit terminal frame");
    writer.Publish(3); Assert(reader.Read().Status == TelemetryReadStatus.NonMonotonic, "higher counters cannot resurrect stopped session");
});

Console.WriteLine("Starting separate-process concurrent stress");
var stress = await RunConcurrentStress(); checks.Add(new { name = "19-separate-process-100000-updates", passed = true }); evidence.Add(stress);
Console.WriteLine("PASS 19-separate-process-100000-updates");
await CheckInterruptedChild(); checks.Add(new { name = "20-writer-process-crash-during-odd-publication", passed = true });
Console.WriteLine("PASS 20-writer-process-crash-during-odd-publication");

var options = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
options.Converters.Add(new JsonStringEnumConverter());
var output = new { passed = true, scenarios = checks.Count, concurrentUpdates = 100000, liveGameTested = false,
    nativeBridgeTested = false, actualAudioTested = false, checks, evidence };
Directory.CreateDirectory(lab); File.WriteAllText(Path.Combine(lab, "telemetry-results.json"), JsonSerializer.Serialize(output, options) + "\n");
Console.WriteLine(JsonSerializer.Serialize(new { output.passed, output.scenarios, output.concurrentUpdates }));
}
catch (Exception error)
{
    Console.Error.WriteLine(error); Environment.ExitCode = 1;
}

static TelemetryEndpoint Endpoint() => new(Environment.ProcessId, Guid.NewGuid(), laboratory: true);
static RadioCoordinator Coordinator() => new(new RadioMap("ets2:profile:dlc", [new("ca", "towna", "a", 0, 0), new("cb", "townb", "b", 10000, 0)],
    [new("a"), new("b")], [new("a1", "a"), new("b1", "b")]));
static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
static bool Exists(TelemetryEndpoint endpoint)
{
    try { using var map = MemoryMappedFile.OpenExisting(endpoint.MappingName, MemoryMappedFileRights.Read); return true; }
    catch (FileNotFoundException) { return false; }
}
static async Task<(Process Process, TelemetryEndpoint Endpoint)> StartChild(string? mode = null)
{
    var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
    var session = Guid.NewGuid(); info.ArgumentList.Add(typeof(LabPublisher).Assembly.Location); info.ArgumentList.Add("--writer"); info.ArgumentList.Add(session.ToString("D"));
    if (mode is not null) info.ArgumentList.Add(mode);
    var process = Process.Start(info) ?? throw new Exception("Child process failed to start");
    try
    {
        var hello = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
        using var doc = JsonDocument.Parse(hello ?? throw new Exception("No writer hello"));
        var endpoint = new TelemetryEndpoint(doc.RootElement.GetProperty("pid").GetInt32(), session, true);
        Assert(endpoint.MappingName == doc.RootElement.GetProperty("mappingName").GetString() && endpoint.WriterPid == process.Id, "child identity");
        return (process, endpoint);
    }
    catch { if (!process.HasExited) process.Kill(entireProcessTree: true); process.Dispose(); throw; }
}
static async Task<object> RunConcurrentStress()
{
    var (process, endpoint) = await StartChild();
    using (process)
    {
        try
        {
            var reader = new MappedTelemetryReader(endpoint); process.StandardInput.WriteLine("GO"); process.StandardInput.Flush();
            Assert(await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)) == "FIRST", "writer's first frame");
            Assert(reader.Read().Status == TelemetryReadStatus.Accepted, "actual parent first read");
            process.StandardInput.WriteLine("SEEN"); process.StandardInput.Flush();
            var done = process.StandardOutput.ReadLineAsync(); var watch = Stopwatch.StartNew();
            long accepted = 0, busy = 0, duplicates = 0, lastSequence = 2;
            while (!done.IsCompleted || lastSequence != 200000)
            {
                if (watch.Elapsed > TimeSpan.FromSeconds(30)) throw new Exception("Stress did not finish within laboratory timeout");
                var result = reader.Read();
                if (result.Status == TelemetryReadStatus.Accepted)
                {
                    var f = result.Frame!; var n = f.Sequence / 2;
                    Assert(f.Sequence > lastSequence && f.Heartbeat == n * 3 && f.X == n && f.Z == -n &&
                        f.GameVersion == $"1.61.{n % 17}.{n % 13}" && f.Active && f.Paused == (n % 2 == 0) && f.PositionValid == (n % 3 != 0) &&
                        result.LoadCounter == n / 10000 && result.TeleportCounter == n / 15000, "torn frame was accepted");
                    lastSequence = f.Sequence; accepted++;
                }
                else if (result.Status == TelemetryReadStatus.Busy) busy++;
                else if (result.Status == TelemetryReadStatus.Duplicate) duplicates++;
                else throw new Exception("Unexpected stress status " + result.Status);
            }
            using var completion = JsonDocument.Parse((await done) ?? throw new Exception("Writer did not complete"));
            Assert(completion.RootElement.GetProperty("completed").GetInt32() == 100000 && accepted >= 10, "writer/reader insufficient overlap");
            process.StandardInput.WriteLine("CLOSE"); process.StandardInput.Flush();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Assert(process.ExitCode == 0 && !Exists(endpoint), "stress child clean exit and handles closed");
            return new { concurrentUpdates = 100000, writerPid = process.Id, readerPid = Environment.ProcessId,
                distinctSnapshotsAfterFirst = accepted, rejectedBusy = busy, duplicates, lastSequence, inconsistentAccepted = 0, elapsedMilliseconds = watch.ElapsedMilliseconds };
        }
        finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); } }
    }
}
static async Task CheckInterruptedChild()
{
    var (process, endpoint) = await StartChild("interrupt");
    using (process)
    {
        try
        {
            process.StandardInput.WriteLine("GO"); process.StandardInput.Flush();
            Assert(await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)) == "ODD", "odd write held");
            var reader = new MappedTelemetryReader(endpoint);
            Assert(reader.Read().Status == TelemetryReadStatus.Busy, "incomplete child publication rejected");
            process.Kill(entireProcessTree: true); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Assert(reader.Read().Status == TelemetryReadStatus.Missing && !Exists(endpoint), "crashed writer does not create false session");
        }
        finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); } }
    }
}
