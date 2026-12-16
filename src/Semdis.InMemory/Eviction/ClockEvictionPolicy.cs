using System.Diagnostics.CodeAnalysis;

namespace Semdis.InMemory;

/// <summary>Second-chance CLOCK eviction: insertion order, with a reprieve for entries hit since the last pass.</summary>
public sealed class ClockEvictionPolicy : IEvictionPolicy
{
    private readonly Lock _queueLock = new();
    private Queue<CacheEntry> _clock = new();

    /// <inheritdoc/>
    public bool ObservesAccess => false; // the hit path sets the entry's own referenced flag

    /// <inheritdoc/>
    public int Length
    {
        get
        {
            lock (_queueLock)
            {
                return _clock.Count;
            }
        }
    }

    /// <summary>Gets a value indicating whether the current thread holds the policy's lock. For tests.</summary>
    internal bool IsLockHeldByCurrentThread => _queueLock.IsHeldByCurrentThread;

    /// <inheritdoc/>
    public void OnAdded(CacheEntry entry, int liveCount)
    {
        int liveBound = (2 * liveCount) + 1024;
        lock (_queueLock)
        {
            _clock.Enqueue(entry);
            if (_clock.Count > liveBound)
            {
                _clock = Rebuild(_clock);
            }
        }
    }

    /// <inheritdoc/>
    public void OnAccessed(CacheEntry entry)
    {
        // Not observed: MarkReferenced on the entry is the whole hit-path cost.
    }

    /// <inheritdoc/>
    public bool TryTakeVictim(ref CacheEntry? justAdded, ref int reprieveBudget, [NotNullWhen(true)] out CacheEntry? victim)
    {
        while (true)
        {
            lock (_queueLock)
            {
                if (!_clock.TryDequeue(out victim))
                {
                    return false; // nothing left to evict; concurrent writers will converge
                }
            }

            if (victim.IsRemoved)
            {
                continue;
            }

            if (ReferenceEquals(victim, justAdded))
            {
                justAdded = null; // pass over it once
                Requeue(victim);
                continue;
            }

            if (victim.IsReferenced && reprieveBudget > 0)
            {
                reprieveBudget--;
                victim.TryClearReferenced();
                Requeue(victim);
                continue;
            }

            return true;
        }
    }

    /// <inheritdoc/>
    public void Compact()
    {
        lock (_queueLock)
        {
            _clock = Rebuild(_clock);
        }
    }

    private static Queue<CacheEntry> Rebuild(Queue<CacheEntry> queue)
    {
        var rebuilt = new Queue<CacheEntry>(queue.Count);
        foreach (CacheEntry entry in queue)
        {
            if (!entry.IsRemoved)
            {
                rebuilt.Enqueue(entry);
            }
        }

        return rebuilt;
    }

    private void Requeue(CacheEntry entry)
    {
        lock (_queueLock)
        {
            _clock.Enqueue(entry);
        }
    }
}
