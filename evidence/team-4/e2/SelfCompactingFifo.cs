// The best a third party can do with today's public API: rebuild the queue when removed entries pile up.
using Semdis.Abstractions.Results;

public sealed class SelfCompactingFifo : FifoEvictionPolicy
{
    public override void OnAdded(CacheEntry entry, int liveCount)
    {
        base.OnAdded(entry, liveCount);
        if (Length > (2 * liveCount) + 16) { Compact(); }
    }
}
