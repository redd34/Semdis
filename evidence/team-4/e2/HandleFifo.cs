// With change.patch: the queue holds a handle, so the store's removal frees the entry at once, as for ClockEvictionPolicy.
using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Eviction;
using Semdis.Abstractions.Results;

public sealed class HandleFifo : EvictionPolicyBase
{
    private readonly Lock _gate = new();
    private Queue<CacheEntryHandle> _queue = new();

    public override int Length { get { lock (_gate) { return _queue.Count; } } }

    public override void OnAdded(CacheEntry entry, int liveCount)
    {
        lock (_gate)
        {
            _queue.Enqueue(entry.GetHandle());
            if (_queue.Count > (2 * liveCount) + 16) { Rebuild(); }
        }
    }

    public override bool TryTakeVictim(ref CacheEntry? justAdded, ref int reprieveBudget, [NotNullWhen(true)] out CacheEntry? victim)
    {
        lock (_gate)
        {
            while (_queue.TryDequeue(out CacheEntryHandle handle))
            {
                victim = handle.Entry;
                if (victim is { IsRemoved: false }) { return true; }
            }
        }

        victim = null;
        return false;
    }

    public override void Compact() { lock (_gate) { Rebuild(); } }

    private void Rebuild() => _queue = new(_queue.Where(h => h.Entry is not null));
}
