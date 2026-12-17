using Semdis.Abstractions.Results;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Expiry;

/// <summary>Orders entries with a time to live by expiry timestamp so writes can drain expired ones.</summary>
internal sealed class ExpiryTracker
{
    private readonly Lock _heapLock = new();
    private PriorityQueue<CacheEntry, long> _expiry = new();

    public int Length
    {
        get
        {
            lock (_heapLock)
            {
                return _expiry.Count;
            }
        }
    }

    public bool IsLockHeldByCurrentThread => _heapLock.IsHeldByCurrentThread;

    public void Add(CacheEntry entry, int liveCount)
    {
        int liveBound = (2 * liveCount) + InMemoryConstants.ExpiryHeap.HeapSlack;
        lock (_heapLock)
        {
            _expiry.Enqueue(entry, entry.ExpiresAtTimestamp);
            if (_expiry.Count > liveBound)
            {
                _expiry = Rebuild(_expiry);
            }
        }
    }

    /// <summary>Removes and returns the next entry that expired by <paramref name="now"/>, if any.</summary>
    public bool TryTakeExpired(long now, out CacheEntry? entry)
    {
        lock (_heapLock)
        {
            if (!_expiry.TryPeek(out entry, out long expiresAt) || expiresAt > now)
            {
                entry = null;
                return false;
            }

            _expiry.Dequeue();
            return true;
        }
    }

    public void Compact()
    {
        lock (_heapLock)
        {
            _expiry = Rebuild(_expiry);
        }
    }

    private static PriorityQueue<CacheEntry, long> Rebuild(PriorityQueue<CacheEntry, long> heap)
    {
        var rebuilt = new PriorityQueue<CacheEntry, long>(heap.Count);
        foreach ((CacheEntry entry, long priority) in heap.UnorderedItems)
        {
            if (!entry.IsRemoved)
            {
                rebuilt.Enqueue(entry, priority);
            }
        }

        return rebuilt;
    }
}
