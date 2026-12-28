using System.Diagnostics;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Partitioning;

/// <summary>The entries of one scope: an exact-match index, a dense entry list, slot-aligned expiry timestamps, a tag index and a vector index.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "A dropped partition may still be locked by a thread that fetched it earlier; disposing the lock would turn its retry into an exception.")]
internal sealed class Partition
{
    // Not IDisposable on purpose: a dropped partition may still be locked by a thread that obtained it
    // earlier and will observe Dead; disposing the lock would turn that retry into an exception.
    public readonly ReaderWriterLockSlim Lock = new(LockRecursionPolicy.NoRecursion);
    public readonly Dictionary<string, int> IndexByKey;
    public readonly Dictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> SpanIndex;
    public readonly List<CacheEntry> Entries = [];
    public readonly IVectorIndex Index;
    public long Version;
    public bool Dead;
    private readonly TagIndex _tags = new();
    private long[] _expiresAt = new long[InMemoryConstants.PartitionStorage.InitialExpiryCapacity];

    public Partition(StringComparer comparer, IVectorIndex index, long version)
    {
        IndexByKey = new Dictionary<string, int>(comparer);
        SpanIndex = IndexByKey.GetAlternateLookup<ReadOnlySpan<char>>();
        Index = index;
        Version = version;
    }

    /// <summary>Gets the expiry timestamps of the entries, slot-aligned with <see cref="Entries"/>.</summary>
    public ReadOnlySpan<long> ExpiresAt => _expiresAt.AsSpan(0, Entries.Count);

    /// <summary>Appends an entry. Caller holds the write lock and has registered the key in <see cref="IndexByKey"/>.</summary>
    public void Append(CacheEntry entry)
    {
        int slot = Entries.Count;

        // The index call is the only one that can fail (it is a plug-in), so it runs first: if it throws,
        // nothing else has been touched and the caller only has to unregister the key.
        int added = Index.Add(entry.Vector);
        if (added != slot)
        {
            throw new InvalidOperationException($"{Index.GetType().Name}.Add returned slot {added}, expected {slot}.");
        }

        if (slot == _expiresAt.Length)
        {
            Array.Resize(ref _expiresAt, slot * 2);
        }

        Entries.Add(entry);
        _expiresAt[slot] = entry.ExpiresAtTimestamp;
        _tags.Add(entry);
    }

    /// <summary>Replaces the entry in <paramref name="slot"/> in place.</summary>
    public void ReplaceAt(int slot, CacheEntry entry)
    {
        Index.Replace(slot, entry.Vector); // fallible plug-in call first; a throw leaves the old entry in place
        _tags.Remove(Entries[slot]);
        Entries[slot] = entry;
        _expiresAt[slot] = entry.ExpiresAtTimestamp;
        _tags.Add(entry);
    }

    /// <summary>Removes <paramref name="slot"/> by swapping the last entry into it, keeping every parallel structure aligned.</summary>
    public void RemoveAt(int slot)
    {
        int last = Entries.Count - 1;
        CacheEntry entry = Entries[slot];

        // Plug-in call first; a throw leaves every structure untouched (apart from the index's own state).
        int moved0 = Index.RemoveAt(slot);
        int expectedMoved = slot != last ? last : -1;
        if (moved0 != expectedMoved)
        {
            throw new InvalidOperationException($"{Index.GetType().Name}.RemoveAt returned {moved0}, expected {expectedMoved}.");
        }

        IndexByKey.Remove(entry.CanonicalKey);
        _tags.Remove(entry);
        if (slot != last)
        {
            CacheEntry moved = Entries[last];
            Entries[slot] = moved;
            _expiresAt[slot] = _expiresAt[last];
            IndexByKey[moved.CanonicalKey] = slot;
        }

        Entries.RemoveAt(last);
    }

    /// <summary>
    /// Waits until the lookups that queued behind the write lock have it. A thread that takes the lock again at once gets it before they wake up,
    /// so without this a run of short writes blocks them as long as one long write. Caller has just released the write lock.
    /// </summary>
    public void LetWaitingReadersIn()
    {
        long start = Stopwatch.GetTimestamp();
        var wait = default(SpinWait);
        while (Lock.WaitingReadCount > 0 && Stopwatch.GetElapsedTime(start) < InMemoryConstants.PartitionStorage.MaxReaderHandover)
        {
            wait.SpinOnce();
        }
    }

    /// <summary>Gets a copy of the list of entries that have <paramref name="tag"/> (ordinal). Caller holds the write lock.</summary>
    public CacheEntry[] EntriesWithTag(string tag) => _tags.EntriesWith(tag);

    /// <summary>Removes every entry from the vector index only (the fallible step). Call before <see cref="ClearEntries"/>.</summary>
    public void ClearIndex() => Index.Clear();

    /// <summary>Removes every entry from the entry list, exact-match index and tag index. Call after <see cref="ClearIndex"/>.</summary>
    public void ClearEntries()
    {
        Entries.Clear();
        IndexByKey.Clear();
        _tags.Clear();
    }

    /// <summary>Checks that every parallel structure agrees. For tests.</summary>
    public void ValidateAlignment()
    {
        if (Index.Count != Entries.Count)
        {
            throw new InvalidOperationException(InMemoryConstants.Messages.VectorIndexAndEntryListSizesDiffer);
        }

        for (int i = 0; i < Entries.Count; i++)
        {
            if (_expiresAt[i] != Entries[i].ExpiresAtTimestamp)
            {
                throw new InvalidOperationException(InMemoryConstants.Messages.ExpiryTimestampsNotAligned);
            }
        }

        if (!_tags.Matches(Entries))
        {
            throw new InvalidOperationException(InMemoryConstants.Messages.TagIndexAndEntriesDiffer);
        }
    }
}
