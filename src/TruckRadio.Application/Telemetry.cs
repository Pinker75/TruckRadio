namespace TruckRadio.Application;

public enum ConnectionState { Disconnected, WaitingForDriving, Driving, Paused, Stale, Incompatible, Ambiguous }
public enum PositionEvent { None, Load, Teleport }

// Synthetic contract, not the final MMF wire format. No profile names or trip data.
public sealed record TelemetryFrame(string Game, string GameVersion, int ProtocolVersion,
    string SourceId, string SessionId, long Sequence, long Heartbeat, bool Active, bool Paused,
    bool PositionValid, double X, double Z, PositionEvent PositionEvent = PositionEvent.None);

internal sealed class TelemetryTracker
{
    private readonly Dictionary<(string, string), (long Sequence, long Heartbeat, long At)> watermarks = [];
    private (string, string)? identity;
    private readonly HashSet<(string, string)> retired = [];
    private int remaining;
    private long? receivedAt;
    public string? SelectedSource { get; private set; }
    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;
    public TelemetryFrame? Current { get; private set; }
    // Audio only: a pause may retain the last confirmed driving position.
    // It never supplies coordinates to Auto or bypasses the resume gate.
    public TelemetryFrame? ReceptionPosition { get; private set; }

    public void SelectSource(string? source)
    {
        if (source is not null && string.IsNullOrWhiteSpace(source)) throw new ArgumentException("Empty source");
        SelectedSource = source;
        Suspend(ConnectionState.Disconnected);
    }

    public void ResetPositionGate() { remaining = 3; Current = ReceptionPosition = null; State = ConnectionState.WaitingForDriving; }
    public void RejectPosition() => Suspend(ConnectionState.WaitingForDriving);
    public void ReportUnavailable(ConnectionState state)
    {
        if (state is not (ConnectionState.Disconnected or ConnectionState.WaitingForDriving or ConnectionState.Stale or
            ConnectionState.Incompatible or ConnectionState.Ambiguous)) throw new ArgumentException("Not an unavailable-source state");
        if (State == ConnectionState.Stale && state == ConnectionState.WaitingForDriving) return;
        Suspend(state);
    }

    public void Tick(long now)
    {
        if (State is ConnectionState.Driving or ConnectionState.WaitingForDriving or ConnectionState.Paused &&
            receivedAt is long at && now - at > 3000) Suspend(ConnectionState.Stale);
    }

    public bool Observe(IReadOnlyList<TelemetryFrame> frames, long now)
    {
        var candidates = frames.Where(f => SelectedSource is null || f.SourceId == SelectedSource).ToArray();
        if (candidates.Length == 0) { Suspend(ConnectionState.Disconnected); return false; }
        if (candidates.Length != 1) { Suspend(ConnectionState.Ambiguous); return false; }
        var f = candidates[0];
        if (f.Game != "ets2" || !Version.TryParse(f.GameVersion, out var version) || !GameCompatibility.IsCandidate(version) || f.ProtocolVersion != 1)
        { Suspend(ConnectionState.Incompatible); return false; }
        if (string.IsNullOrWhiteSpace(f.SourceId) || string.IsNullOrWhiteSpace(f.SessionId) ||
            f.SourceId.Length > 128 || f.SessionId.Length > 128 || f.Sequence < 1 || f.Heartbeat < 0 ||
            !Enum.IsDefined(f.PositionEvent) || (f.PositionValid && (!double.IsFinite(f.X) || !double.IsFinite(f.Z) ||
                !double.IsFinite(f.X * f.X + f.Z * f.Z))))
        { Suspend(ConnectionState.WaitingForDriving); return false; }
        var key = (f.SourceId, f.SessionId);
        if (retired.Contains(key)) { Suspend(ConnectionState.WaitingForDriving); return false; }
        if (watermarks.TryGetValue(key, out var previous) && (f.Sequence <= previous.Sequence || f.Heartbeat <= previous.Heartbeat))
        {
            if (remaining > 0) remaining = 3;
            Tick(now); // A duplicate never refreshes the receive clock or position.
            return false;
        }
        // Bounded identities; refuse excess sources rather than forget replay protection.
        if (!watermarks.ContainsKey(key) && watermarks.Count >= 64)
        { Suspend(ConnectionState.Ambiguous); return false; }
        watermarks[key] = (f.Sequence, f.Heartbeat, now);
        if (identity is { } old && old != key)
        {
            ReceptionPosition = null;
            if (old.Item1 == key.Item1) retired.Add(old);
            remaining = 3;
        }
        identity = key;
        receivedAt = now;
        Current = f;
        if (!f.Active) { Suspend(ConnectionState.WaitingForDriving); return false; }
        if (!f.PositionValid || f.PositionEvent != PositionEvent.None) ReceptionPosition = null;
        if (f.Paused) { Suspend(ConnectionState.Paused); return false; }
        if (!f.PositionValid) { Suspend(ConnectionState.WaitingForDriving); return false; }
        if (f.PositionEvent != PositionEvent.None) remaining = 3;
        if (remaining > 0 && --remaining > 0) { ReceptionPosition = null; State = ConnectionState.WaitingForDriving; return false; }
        State = ConnectionState.Driving;
        ReceptionPosition = f;
        return true;
    }

    private void Suspend(ConnectionState state)
    {
        State = state;
        Current = null;
        if (state != ConnectionState.Paused) ReceptionPosition = null;
        remaining = 3;
    }
}
