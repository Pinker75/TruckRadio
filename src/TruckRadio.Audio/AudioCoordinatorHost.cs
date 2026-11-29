using TruckRadio.Application;

namespace TruckRadio.Audio;

/// <summary>One host serializes UI/replay, transport feedback and coordinator actions.</summary>
public sealed class AudioCoordinatorHost(RadioCoordinator coordinator,IAudioPlayer player) : IAsyncDisposable
{
    private readonly SemaphoreSlim gate=new(1,1);
    private readonly List<Task> pending=new();
    public CoordinatorSnapshot State=>coordinator.State;
    public async Task<CoordinatorSnapshot> DispatchAsync(long atMilliseconds,RadioEvent input)
    {
        await gate.WaitAsync();
        try {
            // Volume feedback must precede the next q calculation: p is the current mixed gain.
            foreach(var feedback in player.DrainFeedback()) {coordinator.Dispatch(atMilliseconds,feedback);Submit();}
            coordinator.Dispatch(atMilliseconds,input);Submit();
            foreach(var feedback in player.DrainFeedback()) {coordinator.Dispatch(atMilliseconds,feedback);Submit();}
            return coordinator.State;
        } finally {gate.Release();}
    }
    private void Submit()
    {
        var actions=coordinator.DrainActions();
        if(player is IBatchedAudioPlayer batched&&actions.Count>0)pending.Add(batched.ApplyBatchAsync(actions));
        else foreach(var action in actions)pending.Add(player.ApplyAsync(action));
        // Surface lifecycle failures and retain only operations still awaiting native completion.
        for(int i=pending.Count-1;i>=0;i--)if(pending[i].IsCompleted) {pending[i].GetAwaiter().GetResult();pending.RemoveAt(i);}
    }
    public async Task FlushAsync()
    {
        await gate.WaitAsync();
        try {await player.FlushAsync();await Task.WhenAll(pending);pending.Clear();}
        finally {gate.Release();}
    }
    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync();
        try {await player.DisposeAsync();await Task.WhenAll(pending);pending.Clear();}
        finally {gate.Release();}
    }
}
