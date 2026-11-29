using TruckRadio.Application;

namespace TruckRadio.Telemetry;

public sealed record TelemetryPoll(TelemetryReadResult ReadResult, RadioEvent Event);

public sealed class MappedTelemetrySource
{
    private readonly MappedTelemetryReader reader;
    public MappedTelemetrySource(TelemetryEndpoint endpoint) => reader = new(endpoint);
    public TelemetryPoll Poll(double randomSample = 0.5)
    {
        var result = reader.Read();
        // A coherent duplicate goes through the existing watermark guard: no freshness credit.
        RadioEvent input = result.Status switch
        {
            TelemetryReadStatus.Accepted or TelemetryReadStatus.Duplicate => new Frames([result.Frame!], randomSample),
            TelemetryReadStatus.Missing or TelemetryReadStatus.Stopped => new SourceUnavailable(ConnectionState.Disconnected),
            TelemetryReadStatus.BadMagic or TelemetryReadStatus.UnsupportedVersion or TelemetryReadStatus.UnsupportedGame or
                TelemetryReadStatus.IdentityMismatch => new SourceUnavailable(ConnectionState.Incompatible),
            _ => new SourceUnavailable(ConnectionState.WaitingForDriving)
        };
        return new(result, input);
    }
}
