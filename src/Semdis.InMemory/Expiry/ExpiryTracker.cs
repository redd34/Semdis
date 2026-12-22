using System.Runtime.CompilerServices;
using Semdis.Abstractions.Results;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Expiry;

/// <summary>Orders entries with a time to live by expiry timestamp so writes can drain expired ones.</summary>
internal sealed class ExpiryTracker
{
    private readonly Lock _heapLock = new();
    private PriorityQueue<StrongBox<CacheEntry?>, long> _expiry = new(); // boxes, so a removed entry is not kept alive by its heap node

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
            _expiry.Enqueue(entry.TrackingBox, entry.ExpiresAtTimestamp);
            if (_expiry.Count > liveBound)
            {
                _expiry = Rebuild(_expiry);
            }
        }
    }

    /// <summary>
    /// Takes the next node that expired by <paramref name="now"/>, if any. <paramref name="entry"/> is <see langword="null"/>
    /// when that entry was already removed from the store.
    /// </summary>
    public bool TryTakeExpired(long now, out CacheEntry? entry)
    {
        lock (_heapLock)
        {
            if (!_expiry.TryPeek(out StrongBox<CacheEntry?>? box, out long expiresAt) || expiresAt > now)
            {
                entry = null;
                return false;
            }

            _expiry.Dequeue();
            entry = box.Value;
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

    private static PriorityQueue<StrongBox<CacheEntry?>, long> Rebuild(PriorityQueue<StrongBox<CacheEntry?>, long> heap)
    {
        var rebuilt = new PriorityQueue<StrongBox<CacheEntry?>, long>(heap.Count);
        foreach ((StrongBox<CacheEntry?> box, long priority) in heap.UnorderedItems)
        {
            if (box.Value is not null)
            {
                rebuilt.Enqueue(box, priority);
            }
        }

        return rebuilt;
    }
}
