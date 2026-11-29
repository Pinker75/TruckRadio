namespace TruckRadio.Application;

public sealed record ReplayEntry(long AtMilliseconds, RadioEvent Event);
public sealed record ReplayObservation(long AtMilliseconds, CoordinatorSnapshot State, IReadOnlyList<AudioAction> Actions);

public static class Replay
{
    // Stable supplied order, including events sharing a timestamp. No timers or wall-clock sleeps.
    public static IReadOnlyList<ReplayObservation> Run(RadioCoordinator coordinator, IEnumerable<ReplayEntry> entries)
    {
        var result = new List<ReplayObservation>();
        foreach (var entry in entries)
            result.Add(new(entry.AtMilliseconds, coordinator.Dispatch(entry.AtMilliseconds, entry.Event), coordinator.DrainActions()));
        return result.AsReadOnly();
    }
}
