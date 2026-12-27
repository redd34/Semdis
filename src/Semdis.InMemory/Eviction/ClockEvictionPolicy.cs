using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Semdis.Abstractions.Eviction;
using Semdis.Abstractions.Results;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Eviction;

/// <summary>Second-chance CLOCK eviction: insertion order, with a reprieve for entries hit since the last pass.</summary>
public class ClockEvictionPolicy : EvictionPolicyBase
{
    private readonly Lock _queueLock = new();
    private readonly int _slack;
    private Queue<StrongBox<CacheEntry?>> _clock = new(); // boxes, so a removed entry is not kept alive by its queue slot

    /// <summary>Initializes a new instance of the <see cref="ClockEvictionPolicy"/> class.</summary>
    public ClockEvictionPolicy()
        : this(InMemoryConstants.EvictionQueue.QueueSlack)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ClockEvictionPolicy"/> class that keeps fewer slots of removed entries.</summary>
    /// <param name="slack">The queue is rebuilt when it is longer than twice the live count plus this.</param>
    internal ClockEvictionPolicy(int slack) => _slack = slack;

    /// <inheritdoc/>
    public override bool ObservesAccess => false; // the hit path sets the entry's own referenced flag

    /// <inheritdoc/>
    public override int Length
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
    public override void OnAdded(CacheEntry entry, int liveCount)
    {
        int liveBound = (2 * liveCount) + _slack;
        lock (_queueLock)
        {
            _clock.Enqueue(entry.TrackingBox);
            if (_clock.Count > liveBound)
            {
                _clock = Rebuild(_clock);
            }
        }
    }

    /// <inheritdoc/>
    public override void OnAccessed(CacheEntry entry)
    {
        // Not observed: MarkReferenced on the entry is the whole hit-path cost.
    }

    /// <inheritdoc/>
    public override bool TryTakeVictim(ref CacheEntry? justAdded, ref int reprieveBudget, [NotNullWhen(true)] out CacheEntry? victim)
    {
        while (true)
        {
            StrongBox<CacheEntry?>? box;
            lock (_queueLock)
            {
                if (!_clock.TryDequeue(out box))
                {
                    victim = null;
                    return false; // nothing left to evict; concurrent writers will converge
                }
            }

            victim = box.Value;
            if (victim is null || victim.IsRemoved)
            {
                continue;
            }

            if (ReferenceEquals(victim, justAdded))
            {
                justAdded = null; // pass over it once
                Requeue(box);
                continue;
            }

            if (victim.IsReferenced && reprieveBudget > 0)
            {
                reprieveBudget--;
                victim.TryClearReferenced();
                Requeue(box);
                continue;
            }

            return true;
        }
    }

    /// <inheritdoc/>
    public override void Compact()
    {
        lock (_queueLock)
        {
            _clock = Rebuild(_clock);
        }
    }

    private static Queue<StrongBox<CacheEntry?>> Rebuild(Queue<StrongBox<CacheEntry?>> queue)
    {
        var rebuilt = new Queue<StrongBox<CacheEntry?>>(queue.Count);
        while (queue.TryDequeue(out StrongBox<CacheEntry?>? box))
        {
            if (box.Value is not null)
            {
                rebuilt.Enqueue(box);
            }
        }

        return rebuilt;
    }

    private void Requeue(StrongBox<CacheEntry?> box)
    {
        lock (_queueLock)
        {
            _clock.Enqueue(box);
        }
    }
}
