namespace TruckRadio.Application;

internal sealed class RecoveryBudget
{
    private readonly Dictionary<string, Queue<long>> attempts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> quarantine = new(StringComparer.Ordinal);
    public bool Available(string key, long now) => !quarantine.TryGetValue(key, out var until) || now >= until;
    public long NextAvailableAt(string key,long now)
    {
        long next=quarantine.TryGetValue(key,out var until)?Math.Max(now,until):now;
        if(attempts.TryGetValue(key,out var times)) {
            while(times.TryPeek(out var at)&&now-at>=60_000)times.Dequeue();
            if(times.Count>=3)next=Math.Max(next,checked(times.Peek()+60_000));
        }
        return next;
    }
    public void Failed(string key,long now)
    {
        if(!attempts.TryGetValue(key,out var times))return;
        while(times.TryPeek(out var at)&&now-at>=60_000)times.Dequeue();
        if(times.Count>=3)Quarantine(key,now);
    }
    public bool TryAttempt(string key, long now)
    {
        if (!Available(key, now)) return false;
        if (!attempts.TryGetValue(key, out var times)) attempts[key] = times = new();
        while (times.TryPeek(out var at) && now - at >= 60_000) times.Dequeue();
        if (times.Count >= 3) { Quarantine(key, now); return false; }
        times.Enqueue(now);
        return true;
    }
    public void Quarantine(string key, long now) => quarantine[key] = checked(now + 300_000);
}
