using Semdis.Abstractions.Results;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Eviction;

/// <summary>What one tenant holds in the store, over all its scopes, and the CLOCK queue of its entries.</summary>
/// <param name="shares">The accounting this usage is part of, which knows the share of a tenant.</param>
internal sealed class TenantUsage(TenantShares shares)
{
    private readonly Lock _usageLock = new();
    private int _count;
    private long _bytes;
    private bool _closed;

    public int Count => Volatile.Read(ref _count);

    public long Bytes => Volatile.Read(ref _bytes);

    public bool IsOverShare => Count > shares.MaxEntries || Bytes > shares.MaxBytes;

    public ClockEvictionPolicy Clock { get; } = new(InMemoryConstants.EvictionQueue.TenantQueueSlack);

    public bool IsLockHeldByCurrentThread => _usageLock.IsHeldByCurrentThread || Clock.IsLockHeldByCurrentThread;

    /// <summary>Counts <paramref name="entry"/>. Caller holds the entry's partition write lock.</summary>
    /// <returns><see langword="false"/> when the usage is closed: the tenant needs a new one.</returns>
    public bool TryAdd(CacheEntry entry)
    {
        lock (_usageLock)
        {
            if (_closed)
            {
                return false;
            }

            Change(1, entry.EstimatedBytes);
        }

        // Outside the lock, so the two leaf locks never nest. The usage cannot close meanwhile: it counts this entry,
        // which nobody can unlink before the caller releases the partition lock.
        Clock.OnAdded(entry, Count);
        return true;
    }

    /// <summary>Stops counting <paramref name="entry"/>, and closes the usage when it was the last one.</summary>
    /// <returns><see langword="true"/> when the usage is now closed.</returns>
    public bool Remove(CacheEntry entry)
    {
        lock (_usageLock)
        {
            Change(-1, -entry.EstimatedBytes);
            return _closed = _count == 0;
        }
    }

    // Caller holds _usageLock, so the changes of one tenant reach the totals in order and it never counts there for more than its share.
    private void Change(int entries, long bytes)
    {
        long entriesBefore = Math.Min(_count, shares.MaxEntries);
        long bytesBefore = Math.Min(_bytes, shares.MaxBytes);
        _count += entries;
        _bytes += bytes;
        shares.AddWithinShares(Math.Min(_count, shares.MaxEntries) - entriesBefore, Math.Min(_bytes, shares.MaxBytes) - bytesBefore);
    }
}
