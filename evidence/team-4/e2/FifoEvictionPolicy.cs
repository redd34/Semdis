// Copied unchanged from docs/extending/indexes-and-algorithms.md ("Eviction policies").
using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Eviction;
using Semdis.Abstractions.Results;

public class FifoEvictionPolicy : EvictionPolicyBase
{
    private readonly Lock _gate = new();
    private readonly Queue<CacheEntry> _queue = new();

    public override int Length { get { lock (_gate) { return _queue.Count; } } }

    public override void OnAdded(CacheEntry entry, int liveCount)
    {
        lock (_gate) { _queue.Enqueue(entry); }
    }

    public override bool TryTakeVictim(ref CacheEntry? justAdded, ref int reprieveBudget,
        [NotNullWhen(true)] out CacheEntry? victim)
    {
        lock (_gate)
        {
            while (_queue.TryDequeue(out victim))
            {
                if (!victim.IsRemoved) { return true; }
            }
        }
        victim = null;
        return false;
    }

    public override void Compact()
    {
        lock (_gate)
        {
            var live = _queue.Where(e => !e.IsRemoved).ToArray();
            _queue.Clear();
            foreach (var e in live) { _queue.Enqueue(e); }
        }
    }
}
