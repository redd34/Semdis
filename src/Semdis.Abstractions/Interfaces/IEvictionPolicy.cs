using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Results;

namespace Semdis.Abstractions.Interfaces;

/// <summary>Chooses which entries to evict when the store is over budget. One instance serves one store.</summary>
/// <remarks>
/// <see cref="OnAdded"/> is called while the entry's partition write lock is held, and
/// <see cref="OnAccessed"/> while a partition read lock is held (it must be wait-free). Neither may call back
/// into the store. <see cref="TryTakeVictim"/> and <see cref="Compact"/> are called with no partition lock held.
/// All members can run concurrently, so implementations synchronize themselves, and any lock they take must be a
/// leaf lock: never hold it while calling the store, or a partition-lock/policy-lock inversion can deadlock.
/// </remarks>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public interface IEvictionPolicy
{
    /// <summary>Gets a value indicating whether <see cref="OnAccessed"/> is wanted. Read once at construction.</summary>
    bool ObservesAccess { get; }

    /// <summary>Gets the number of tracked entries, including stale ones awaiting cleanup. For tests and metrics.</summary>
    int Length { get; }

    /// <summary>Starts tracking <paramref name="entry"/>.</summary>
    /// <param name="entry">The new entry.</param>
    /// <param name="liveCount">The store's live entry count, to bound tombstone growth.</param>
    void OnAdded(CacheEntry entry, int liveCount);

    /// <summary>Notes a hit when <see cref="ObservesAccess"/> is true.</summary>
    /// <param name="entry">The entry that was hit.</param>
    void OnAccessed(CacheEntry entry);

    /// <summary>Takes the next victim, or returns <see langword="false"/> when nothing can be evicted.</summary>
    /// <remarks>
    /// Each call should return a distinct entry that is still tracked, or <see langword="false"/>. The store skips
    /// victims it cannot unlink (already removed, or from another store), but gives up evicting after a bounded
    /// number of consecutive such victims, so a policy that never yields an unlinkable victim cannot hang a writer.
    /// </remarks>
    /// <param name="justAdded">An entry to pass over once (the entry whose store caused the eviction); set to <see langword="null"/> once passed over.</param>
    /// <param name="reprieveBudget">Remaining second chances for this eviction pass; decremented when one is spent.</param>
    /// <param name="victim">The victim; the caller unlinks it.</param>
    /// <returns><see langword="true"/> when a victim was taken.</returns>
    bool TryTakeVictim(ref CacheEntry? justAdded, ref int reprieveBudget, [NotNullWhen(true)] out CacheEntry? victim);

    /// <summary>Drops tracking state of entries that are no longer in the store.</summary>
    void Compact();
}
