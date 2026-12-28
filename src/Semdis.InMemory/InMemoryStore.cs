using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Indexing;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.InMemory.Constants;
using Semdis.InMemory.Eviction;
using Semdis.InMemory.Expiry;
using Semdis.InMemory.Indexing;
using Semdis.InMemory.Partitioning;
using Semdis.InMemory.Sizing;

namespace Semdis.InMemory;

/// <summary>
/// A thread-safe, in-memory cache that finds stored answers by question text or by the cosine
/// similarity of question embeddings, strictly inside an explicit <see cref="CacheScope"/>.
/// </summary>
/// <remarks>
/// <para>
/// Each scope is a separate partition. A lookup selects the partition by scope equality first and
/// only ever compares text or vectors within it.
/// </para>
/// <para>
/// Exact lookups need no embedding: call <see cref="FindExact"/> first and compute an embedding
/// only if it misses. Semantic lookups return the highest-scoring live entry when its similarity is
/// at least the threshold.
/// </para>
/// <para>
/// All members are safe to call from many threads at once. Lookups of one scope share a reader lock,
/// but while a write to that scope waits for a long lookup to finish, new lookups there queue behind
/// the write. Lookups allocate nothing, except when a question contains
/// decomposed Unicode (for example an accent typed as a separate combining mark), which needs a small
/// buffer to compose. Entries can expire (<see cref="InMemoryStoreOptions.TimeToLive"/>), and the cache
/// can be bounded by entry count and estimated bytes; when full, it evicts entries in insertion
/// order, giving entries that were hit since the last pass a second chance. With
/// <see cref="InMemoryStoreOptions.MaxTenantShare"/> a tenant over its share evicts its own entries first. Under concurrent writes
/// the limits can be exceeded briefly by the entries in flight.
/// </para>
/// <para>
/// Each process owns its cache. Nothing is shared or synchronized between processes, containers or
/// replicas; versions, entry ids and tokens are only meaningful inside one instance. Only
/// <see cref="CacheScope.Fingerprint"/> identifies a scope across processes.
/// </para>
/// <para>
/// Expired entries are never returned. They are physically removed by later writes (a bounded
/// number per write), when the cache must evict, or by <see cref="Compact"/>. There is no
/// background thread.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// var cache = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f });
/// cache.Store(scope, "How do I return an item?", new CachedResponse("Use the returns portal."), questionVector);
///
/// CacheLookupResult result = cache.FindExact(scope, "Can I send my purchase back?");
/// if (!result.IsHit)
/// {
///     result = cache.FindSimilar(scope, paraphraseVector);
/// }
/// </code>
/// </example>
public partial class InMemoryStore : ISemdisStore
{
    // Concurrency model
    // -----------------
    // * Each partition has a ReaderWriterLockSlim: lookups take the read lock, mutations the write lock.
    // * Lock order: a partition lock may be held while taking the eviction policy's or expiry tracker's lock, the usage or queue
    //   lock of a tenant (_tenantShares, only with MaxTenantShare), _partitionGate or concurrent dictionary internals. A partition
    //   lock is never taken while holding one of those leaf locks, and a thread never holds two partition locks. Eviction and
    //   expiry pop under their own leaf lock, release it, then take the partition lock.
    // * _partitionGate makes "read the version floor and publish a new partition" atomic with "raise the
    //   floor and unpublish a dropped partition", so a partition can never be published with a version
    //   below a token that was already invalidated.
    // * A scope with no partition has the version max(_versionFloor, _absentVersions[scope]). Invalidating such a
    //   scope, or dropping its empty partition, records a version for that scope alone (under _partitionGate), so other
    //   scopes' tokens stay valid. Creating the partition takes that version and then forgets the record. When the record
    //   is full, the floor is raised past every recorded version first and the record is cleared, so a scope's version
    //   never goes back. RemoveTenant raises the floor too, because it cannot know every scope of the tenant that a caller holds
    //   a token for. Lock-free readers read the record before the floor, then check for a partition again.
    // * User code under locks: IVectorIndex (all members), IMatchGuard.Accept and IEvictionPolicy.OnAdded run under the
    //   partition lock (write lock for mutators and OnAdded, read lock for TryFindBest, FindBest and Accept), and
    //   IEvictionPolicy.OnAccessed under the read lock. Such code must not call back into the store (the lock is
    //   non-recursive and a re-entrant call throws or deadlocks), and any lock it takes must be a leaf lock that is
    //   never held while calling the store. IEvictionPolicy.TryTakeVictim and Compact run with no partition lock held.
    //   TimeProvider and the size estimator are only called with no lock held.
    // * IVectorIndex mutators must not throw. If one does anyway, the store changes nothing else (it calls the index
    //   first and updates entries and counters only after it succeeds), so the exception propagates with the
    //   store's own structures consistent; the index's internal state is then the plug-in's responsibility.
    // * Exactly one thread unlinks an entry (setting Removed under the partition write lock), and only
    //   that thread refunds its bytes, decrements the count and removes it from the id index.
    // * With MaxTenantShare, an entry is in two queues: the eviction policy's and its tenant's. Whichever yields it first, unlinking
    //   it empties the box that both hold, so the other one skips it. The hit flag is shared too: a pass of either queue spends it.
    //   A tenant's usage goes up and down with _count, under the partition write lock.
    // * With MaxTenantShare, the global eviction does not compare _count and _bytes with the limits but the totals of _tenantShares,
    //   where each tenant counts for at most its share. Between a write that takes a tenant over its share and the eviction that
    //   follows, the cache can be over a limit, and another writer must not take an entry of a quiet tenant for that. Once no tenant
    //   is over its share both are equal, so the limits still hold when the writers are done.

    private readonly TimeProvider _time;
    private readonly IQuestionNormalizer _normalizer;
    private readonly IVectorIndexFactory _indexFactory;
    private readonly IMatchGuard? _matchGuard;
    private readonly IEvictionPolicy _eviction;
    private readonly TenantShares? _tenantShares;
    private readonly bool _evictionObservesAccess;
    private readonly ISizeEstimator _sizeEstimator;
    private readonly bool _keepSources;
    private readonly ExpiryTracker _expiry = new();
    private readonly TimeSpan? _defaultTimeToLive;
    private readonly int? _maxEntries;
    private readonly long? _maxBytes;
    private readonly long? _maxEntryBytes;

    private readonly ConcurrentDictionary<CacheScope, Partition> _partitions = new();
    private readonly ConcurrentDictionary<Guid, CacheEntry> _byId = new();
    private readonly ConcurrentDictionary<CacheScope, long> _absentVersions = new();

    private long _bytes;
    private int _count;
    private long _versionCounter;
    private long _versionFloor;
    private int _partitionCount;
    private int _sweeping;

    private readonly Lock _partitionGate = new();

    /// <summary>Initializes a new instance of the <see cref="InMemoryStore"/> class.</summary>
    /// <param name="options">The cache configuration. Values are copied; later changes have no effect.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <see cref="InMemoryStoreOptions.MaxEntryBytes"/> exceeds <see cref="InMemoryStoreOptions.MaxBytes"/>, or
    /// <see cref="InMemoryStoreOptions.MaxTenantShare"/> has no limit to take a share of or comes to less than one entry.
    /// </exception>
    public InMemoryStore(InMemoryStoreOptions options)
        : this(options, new InMemoryStoreComponents())
    {
    }

    /// <summary>Initializes a new instance of the <see cref="InMemoryStore"/> class with replacement components.</summary>
    /// <param name="options">The cache configuration. Values are copied; later changes have no effect.</param>
    /// <param name="components">The replaceable parts; <see langword="null"/> members select the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> or <paramref name="components"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <see cref="InMemoryStoreOptions.MaxEntryBytes"/> exceeds <see cref="InMemoryStoreOptions.MaxBytes"/>, or
    /// <see cref="InMemoryStoreOptions.MaxTenantShare"/> has no limit to take a share of or comes to less than one entry.
    /// </exception>
    public InMemoryStore(InMemoryStoreOptions options, InMemoryStoreComponents components)
    {
        ArgumentNullException.ThrowIfNull(components);
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxEntryBytes is long entryCap && options.MaxBytes is long totalCap && entryCap > totalCap)
        {
            throw new ArgumentException(InMemoryConstants.Messages.MaxEntryBytesExceedsMaxBytes, nameof(options));
        }

        SimilarityThreshold = options.SimilarityThreshold;
        _normalizer = components.Normalizer ?? new QuestionNormalizerFactory().Create(options.ExactMatch);
        _indexFactory = components.VectorIndexFactory ?? new FlatVectorIndexFactory();
        _matchGuard = components.MatchGuard;
        _eviction = components.EvictionPolicy ?? new ClockEvictionPolicy();
        _evictionObservesAccess = _eviction.ObservesAccess;
        _sizeEstimator = components.SizeEstimator ?? new DefaultSizeEstimator();
        _defaultTimeToLive = options.TimeToLive == Timeout.InfiniteTimeSpan ? null : options.TimeToLive;
        _maxEntries = options.MaxEntries;
        _maxBytes = options.MaxBytes;
        _maxEntryBytes = options.MaxEntryBytes ?? options.MaxBytes;
        _tenantShares = TenantShares.Create(options);
        if (_tenantShares is not null && _maxEntryBytes is long entryBytes)
        {
            // A larger entry could never stay: it would evict everything its tenant has, and then itself.
            _maxEntryBytes = Math.Min(_tenantShares.MaxBytes, entryBytes);
        }

        _keepSources = options.KeepSources;
        _time = options.TimeProvider;
    }

    /// <summary>
    /// Gets the minimum cosine similarity, inclusive, required for a semantic lookup to hit when no
    /// per-call threshold is given.
    /// </summary>
    public float SimilarityThreshold { get; }

    /// <summary>
    /// Gets the number of entries held across all scopes, including expired entries not yet removed.
    /// Exact when no writes are in progress; under concurrent writes it may briefly exceed
    /// <see cref="InMemoryStoreOptions.MaxEntries"/>.
    /// </summary>
    public int Count => Volatile.Read(ref _count);

    /// <summary>Gets the estimated bytes held across all scopes, as counted against <see cref="InMemoryStoreOptions.MaxBytes"/>.</summary>
    public long EstimatedBytes => Volatile.Read(ref _bytes);

    // ------------------------------------------------------------------------------------------
    // Writes
    // ------------------------------------------------------------------------------------------

    /// <summary>
    /// Stores an answer for a question in a scope, replacing any entry in the same scope with the
    /// same question (compared according to <see cref="InMemoryStoreOptions.ExactMatch"/>).
    /// </summary>
    /// <param name="scope">The partition to store the entry in.</param>
    /// <param name="question">The question text. The entry keeps it exactly as supplied.</param>
    /// <param name="response">The answer to store.</param>
    /// <param name="embedding">
    /// The question's embedding. It must have <see cref="CacheScope.EmbeddingDimensions"/>
    /// components, all finite and not all zero, and a sum of squares that is a normal
    /// single-precision value. The cache keeps a private, unit-length copy.
    /// </param>
    /// <param name="options">Optional time to live and tags. <see cref="CacheEntryOptions.ExpectedScopeVersion"/> must not be set; use <see cref="TryStore"/>.</param>
    /// <returns>The new entry, with a newly assigned <see cref="CacheEntry.Id"/>.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="scope"/>, <paramref name="question"/> or <paramref name="response"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="question"/> is empty (or only white space in a normalized mode),
    /// <paramref name="embedding"/> is invalid for the scope, an option is invalid, or
    /// <see cref="CacheEntryOptions.ExpectedScopeVersion"/> is set. The cache is unchanged.
    /// </exception>
    /// <exception cref="CacheEntryTooLargeException">The entry exceeds the cache's byte limits. The cache is unchanged.</exception>
    public CacheEntry Store(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
    {
        if (options?.ExpectedScopeVersion is not null)
        {
            throw new ArgumentException(InMemoryConstants.Messages.StoreCannotReportStaleScope, nameof(options));
        }

        StoreResult result = TryStore(scope, question, response, embedding, options);
        return result.IsStored
            ? result.Entry
            : throw new CacheEntryTooLargeException(result.EstimatedBytes, _maxEntryBytes ?? long.MaxValue);
    }

    /// <summary>
    /// Stores an answer like <see cref="Store"/>, but reports an oversized entry or an invalidated
    /// scope as a result instead of throwing.
    /// </summary>
    /// <param name="scope">The partition to store the entry in.</param>
    /// <param name="question">The question text.</param>
    /// <param name="response">The answer to store.</param>
    /// <param name="embedding">The question's embedding; see <see cref="Store"/>.</param>
    /// <param name="options">Optional time to live, tags and expected scope version.</param>
    /// <returns>What happened, and the entry if it was stored.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An argument or option is invalid. The cache is unchanged.</exception>
    public StoreResult TryStore(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrEmpty(question);
        ArgumentNullException.ThrowIfNull(response);
        response = _keepSources ? response : response.WithoutSources();
        float[] vector = EmbeddingValidator.CreateNormalizedCopy(embedding, scope.EmbeddingDimensions, nameof(embedding));
        string canonicalKey = CanonicalKeyForStore(question);
        string[] tags = NormalizeTags(options?.Tags, nameof(options));
        TimeSpan? timeToLive = ResolveTimeToLive(options?.TimeToLive, nameof(options));

        long now = _time.GetTimestamp();
        DateTimeOffset utcNow = _time.GetUtcNow();
        long expiresAtTimestamp = long.MaxValue;
        DateTimeOffset? expiresAt = null;
        if (timeToLive is { } ttl)
        {
            long delta = (long)Int128.Min((Int128)ttl.Ticks * _time.TimestampFrequency / TimeSpan.TicksPerSecond, long.MaxValue);
            if (now <= long.MaxValue - delta - 1)
            {
                expiresAtTimestamp = now + delta;
                expiresAt = ttl < DateTimeOffset.MaxValue - utcNow ? utcNow + ttl : DateTimeOffset.MaxValue;
            }

            // Otherwise the lifetime is beyond the clock's range, which is the same as never expiring.
        }

        long bytes = _sizeEstimator.Estimate(question, canonicalKey, response.Text, vector.Length, tags, expiresAtTimestamp != long.MaxValue);
        long extraBytes = DefaultSizeEstimator.EstimateSourceBytes(response.Sources) + (response.Usage is null ? 0 : InMemoryConstants.SizeEstimator.UsageBytes);
        bytes = bytes > long.MaxValue - extraBytes ? long.MaxValue : bytes + extraBytes; // never a negative size, which would pass the limits
        if (_maxEntryBytes is long cap && bytes > cap)
        {
            return new StoreResult(StoreStatus.RejectedTooLarge, null, bytes);
        }

        var entry = new CacheEntry(Guid.CreateVersion7(utcNow), scope, question, canonicalKey, response, vector, tags, expiresAtTimestamp, expiresAt, bytes);

        bool replaced;
        while (true)
        {
            if (GetOrAddPartition(scope, options?.ExpectedScopeVersion) is not { } partition)
            {
                return new StoreResult(StoreStatus.RejectedStaleScope, null, bytes); // stale for an absent scope: no partition is created
            }

            partition.Lock.EnterWriteLock();
            try
            {
                if (partition.Dead)
                {
                    continue; // dropped by Compact between lookup and lock; retry with a fresh partition
                }

                if (options?.ExpectedScopeVersion is long expected && expected != partition.Version)
                {
                    return new StoreResult(StoreStatus.RejectedStaleScope, null, bytes);
                }

                replaced = false;
                ref int slot = ref CollectionsMarshal.GetValueRefOrAddDefault(partition.IndexByKey, canonicalKey, out bool exists);
                if (exists)
                {
                    // Replace in place: same slot, so the dense list and index need no reshuffle.
                    CacheEntry old = partition.Entries[slot];
                    partition.ReplaceAt(slot, entry); // may throw (plug-in index); nothing has been changed yet
                    MarkUnlinked(old);
                    replaced = true;
                }
                else
                {
                    slot = partition.Entries.Count;
                    try
                    {
                        partition.Append(entry);
                    }
                    catch
                    {
                        // The plug-in index failed before anything else was changed: unregister the key again.
                        partition.IndexByKey.Remove(canonicalKey);
                        throw;
                    }
                }

                // Under case-insensitive matching the dictionary may keep the first spelling as its key;
                // lookups and removals compare case-insensitively, so that is harmless.
                _byId[entry.Id] = entry;
                Interlocked.Add(ref _bytes, bytes);
                Interlocked.Increment(ref _count);
                _tenantShares?.Add(entry);
                Enqueue(entry);
                break;
            }
            finally
            {
                partition.Lock.ExitWriteLock();
            }
        }

        DrainExpired(now, InMemoryConstants.Store.DrainPerWrite);
        if (_tenantShares?.Find(scope.TenantId) is { } tenant)
        {
            EvictUntilWithinBudget(entry, tenant);
        }

        EvictUntilWithinBudget(entry, tenant: null);
        SweepEmptyPartitionsIfMany();
        return new StoreResult(replaced ? StoreStatus.Replaced : StoreStatus.Stored, entry, bytes);
    }

    // ------------------------------------------------------------------------------------------
    // Lookups
    // ------------------------------------------------------------------------------------------

    /// <summary>
    /// Finds the live entry in a scope whose question matches <paramref name="question"/> (compared
    /// according to <see cref="InMemoryStoreOptions.ExactMatch"/>). No embedding is required.
    /// </summary>
    /// <param name="scope">The partition to search.</param>
    /// <param name="question">The question text.</param>
    /// <returns>An <see cref="CacheMatchKind.Exact"/> hit with a similarity of <c>1</c>, or a miss.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="scope"/> or <paramref name="question"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="question"/> is empty, or only white space in a normalized mode.</exception>
    public CacheLookupResult FindExact(CacheScope scope, string question)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrEmpty(question);

        if (_normalizer.IsCanonical(question))
        {
            return _partitions.TryGetValue(scope, out Partition? partition)
                ? LookupExact(partition, question, _time.GetTimestamp())
                : CacheLookupResult.Miss;
        }

        return FindExactSlow(scope, question);
    }

    /// <summary>
    /// Finds the live entry in a scope whose embedding is most similar to <paramref name="embedding"/>,
    /// provided the cosine similarity is at least <see cref="SimilarityThreshold"/>.
    /// </summary>
    /// <param name="scope">The partition to search.</param>
    /// <param name="embedding">
    /// The query embedding, subject to the same rules as in <see cref="Store"/>. It does not need
    /// to be normalized and is not modified.
    /// </param>
    /// <returns>A <see cref="CacheMatchKind.Semantic"/> hit carrying the measured similarity, or a miss.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="scope"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="embedding"/> is invalid for the scope.</exception>
    public CacheLookupResult FindSimilar(CacheScope scope, ReadOnlySpan<float> embedding) =>
        FindSimilarCore(scope, embedding, SimilarityThreshold);

    /// <summary>
    /// Finds the most similar live entry like <see cref="FindSimilar(CacheScope, ReadOnlySpan{float})"/>,
    /// using <paramref name="threshold"/> instead of the cache's default.
    /// </summary>
    /// <param name="scope">The partition to search.</param>
    /// <param name="embedding">The query embedding.</param>
    /// <param name="threshold">The inclusive minimum similarity, greater than <c>0</c> and at most <c>1</c>.</param>
    /// <returns>A semantic hit or a miss.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="scope"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="embedding"/> is invalid for the scope.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="threshold"/> is outside (0, 1].</exception>
    public CacheLookupResult FindSimilar(CacheScope scope, ReadOnlySpan<float> embedding, float threshold)
    {
        if (!(threshold > 0f && threshold <= 1f))
        {
            throw new ArgumentOutOfRangeException(nameof(threshold), threshold, InMemoryConstants.Messages.SimilarityThreshold);
        }

        return FindSimilarCore(scope, embedding, threshold);
    }

    /// <summary>
    /// Finds the most similar live entries whose similarity is at least <paramref name="threshold"/>, best first.
    /// </summary>
    /// <remarks>
    /// An entry that the match guard refuses is left out, so fewer can be returned than there are. A result below
    /// <see cref="SimilarityThreshold"/> is a near miss and not an answer; finding it does not count as a use of the entry.
    /// Unlike <see cref="FindSimilar(CacheScope, ReadOnlySpan{float}, float)"/> this allocates the list and its buffers.
    /// </remarks>
    /// <param name="scope">The partition to search.</param>
    /// <param name="embedding">The query embedding.</param>
    /// <param name="count">
    /// The most entries to return, at least <c>1</c>. Ask for a few: with an index other than the flat scan each one costs a search, and
    /// writes to the scope wait meanwhile. There is no upper limit: 1,000 of them from a scope with 6,000 entries can take a second or more.
    /// </param>
    /// <param name="threshold">The inclusive minimum similarity, greater than <c>0</c> and at most <c>1</c>.</param>
    /// <returns>The semantic hits, or an empty list.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="scope"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="embedding"/> is invalid for the scope.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is below 1, or <paramref name="threshold"/> is outside (0, 1].</exception>
    public IReadOnlyList<CacheLookupResult> FindCandidates(CacheScope scope, ReadOnlySpan<float> embedding, int count, float threshold)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        if (!(threshold > 0f && threshold <= 1f))
        {
            throw new ArgumentOutOfRangeException(nameof(threshold), threshold, InMemoryConstants.Messages.SimilarityThreshold);
        }

        float norm = EmbeddingValidator.GetValidatedNorm(embedding, scope.EmbeddingDimensions, nameof(embedding));
        if (!_partitions.TryGetValue(scope, out Partition? partition))
        {
            return [];
        }

        long now = _time.GetTimestamp();
        partition.Lock.EnterReadLock();
        try
        {
            if (partition.Dead)
            {
                return [];
            }

            var results = new List<CacheLookupResult>();
            var best = new VectorMatch[Math.Min(count, partition.Entries.Count)];
            int found = partition.Index.FindBest(embedding, norm, threshold, partition.ExpiresAt, now, best);
            foreach (VectorMatch match in best.AsSpan(0, Math.Clamp(found, 0, best.Length)))
            {
                // The same distrust of the index as in FindSimilarCore, and it must not return an entry twice.
                if ((uint)match.Slot >= (uint)partition.Entries.Count || !(match.Score >= threshold) || partition.ExpiresAt[match.Slot] <= now)
                {
                    continue;
                }

                CacheEntry entry = partition.Entries[match.Slot];
                if (results.Exists(result => ReferenceEquals(result.Entry, entry))
                    || (_matchGuard is not null && !_matchGuard.Accept(new MatchCandidate(embedding, entry, match.Score))))
                {
                    continue;
                }

                if (match.Score >= SimilarityThreshold)
                {
                    RecordHit(entry);
                }

                // An approximate index can find a better one second. Equal ones keep their order.
                int at = results.Count;
                while (at > 0 && results[at - 1].Similarity < match.Score)
                {
                    at--;
                }

                results.Insert(at, CacheLookupResult.SemanticHit(entry, match.Score));
            }

            return results;
        }
        finally
        {
            partition.Lock.ExitReadLock();
        }
    }

    // ------------------------------------------------------------------------------------------
    // Invalidation
    // ------------------------------------------------------------------------------------------

    /// <summary>
    /// Gets a token that changes whenever <paramref name="scope"/> is invalidated by
    /// <see cref="RemoveScope"/>, <see cref="RemoveTenant"/>, <see cref="RemoveByTag"/> or a successful <see cref="Remove(Guid)"/>.
    /// Read it before computing an answer outside the cache and pass it as
    /// <see cref="CacheEntryOptions.ExpectedScopeVersion"/>, so a late answer cannot bring back data
    /// that was invalidated meanwhile.
    /// </summary>
    /// <param name="scope">The scope.</param>
    /// <returns>The current version token.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="scope"/> is <see langword="null"/>.</exception>
    public long GetScopeVersion(CacheScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (_partitions.TryGetValue(scope, out Partition? partition))
        {
            return Volatile.Read(ref partition.Version);
        }

        // Record first, then floor: a full record raises the floor before it is cleared. Then look for a partition
        // again, because one created meanwhile took the recorded version and forgot it.
        long recorded = _absentVersions.TryGetValue(scope, out long version) ? version : 0;
        long floor = Volatile.Read(ref _versionFloor);
        return _partitions.TryGetValue(scope, out partition) ? Volatile.Read(ref partition.Version) : Math.Max(recorded, floor);
    }

    /// <summary>
    /// Removes the entry with <paramref name="entryId"/>. When an entry is removed, its scope's
    /// version changes, so late stores carrying an older token are rejected.
    /// </summary>
    /// <param name="entryId">The entry's <see cref="CacheEntry.Id"/>.</param>
    /// <returns><see langword="true"/> if this call removed the entry; <see langword="false"/> if it was not found.</returns>
    public bool Remove(Guid entryId)
    {
        if (!_byId.TryGetValue(entryId, out CacheEntry? entry) || !_partitions.TryGetValue(entry.Scope, out Partition? partition))
        {
            return false;
        }

        partition.Lock.EnterWriteLock();
        try
        {
            if (partition.Dead || !UnlinkInstance(partition, entry))
            {
                return false;
            }

            BumpVersion(partition);
            return true;
        }
        finally
        {
            partition.Lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Removes the entry with <paramref name="entryId"/> only if it belongs to <paramref name="scope"/>, like
    /// <see cref="Remove(Guid)"/>. An entry of another scope is left alone and no version changes.
    /// </summary>
    /// <param name="scope">The scope the entry must belong to.</param>
    /// <param name="entryId">The entry's <see cref="CacheEntry.Id"/>.</param>
    /// <returns><see langword="true"/> if this call removed the entry; <see langword="false"/> if it was not found in <paramref name="scope"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="scope"/> is <see langword="null"/>.</exception>
    public bool Remove(CacheScope scope, Guid entryId)
    {
        ArgumentNullException.ThrowIfNull(scope);

        // An id names one entry for its whole life and an entry never changes scope, so checking the scope first is race-free.
        return _byId.TryGetValue(entryId, out CacheEntry? entry) && entry.Scope.Equals(scope) && Remove(entryId);
    }

    /// <summary>
    /// Removes every entry in <paramref name="scope"/> and changes its version, so late stores
    /// carrying an older token are rejected. Works even for a scope that holds no entries.
    /// </summary>
    /// <param name="scope">The scope to clear.</param>
    /// <returns>The number of entries removed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="scope"/> is <see langword="null"/>.</exception>
    public int RemoveScope(CacheScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        while (true)
        {
            if (TryGetPartitionOrInvalidateAbsent(scope) is not { } partition)
            {
                return 0;
            }

            partition.Lock.EnterWriteLock();
            try
            {
                if (partition.Dead)
                {
                    continue;
                }

                int removed = partition.Entries.Count;
                partition.ClearIndex(); // fallible plug-in call first; counters change only after it succeeds
                foreach (CacheEntry entry in CollectionsMarshal.AsSpan(partition.Entries))
                {
                    MarkUnlinked(entry);
                }

                partition.ClearEntries();
                BumpVersion(partition);
                return removed;
            }
            finally
            {
                partition.Lock.ExitWriteLock();
            }
        }
    }

    /// <summary>
    /// Removes every entry of a tenant, over all its scopes, and changes the versions of these scopes, so late stores carrying an older token
    /// are rejected, also in a scope that holds no entries.
    /// </summary>
    /// <remarks>
    /// The scopes are cleared one after the other, so lookups can still find entries of a scope that is not cleared yet. The tokens of scopes
    /// of other tenants that hold no entries can change too, which costs their late stores, never an entry.
    /// </remarks>
    /// <param name="tenantId">The tenant (<see cref="CacheScope.TenantId"/>), compared ordinally.</param>
    /// <returns>The number of entries removed.</returns>
    /// <exception cref="ArgumentException"><paramref name="tenantId"/> is not a valid <see cref="CacheScope.TenantId"/>.</exception>
    public int RemoveTenant(string tenantId)
    {
        CacheScope.RequireText(tenantId, nameof(tenantId));

        // The floor first. A partition that is published before this is found below, where its version changes under its own lock. One that is
        // published after it starts at the new floor or above, so it refuses every older token.
        lock (_partitionGate)
        {
            RaiseFloor(Interlocked.Increment(ref _versionCounter));
        }

        int removed = 0;
        foreach ((CacheScope scope, _) in _partitions)
        {
            if (string.Equals(scope.TenantId, tenantId, StringComparison.Ordinal))
            {
                removed += RemoveScope(scope);
            }
        }

        return removed;
    }

    /// <summary>
    /// Removes the entries in <paramref name="scope"/> that carry <paramref name="tag"/> (ordinal), and
    /// changes the scope's version even when none match, because a late store may carry the tag.
    /// Never touches other scopes.
    /// </summary>
    /// <remarks>Lookups run in between when there is much to remove, and can still find entries that are not removed yet. On return, every entry that had the tag when the call began is gone.</remarks>
    /// <param name="scope">The scope to search.</param>
    /// <param name="tag">The tag to match.</param>
    /// <returns>The number of entries removed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tag"/> is empty.</exception>
    public int RemoveByTag(CacheScope scope, string tag)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrEmpty(tag);
        while (true)
        {
            if (TryGetPartitionOrInvalidateAbsent(scope) is not { } partition)
            {
                return 0;
            }

            CacheEntry[] tagged;
            partition.Lock.EnterWriteLock();
            try
            {
                if (partition.Dead)
                {
                    continue;
                }

                // Before the first removal, so a store that read its token earlier is rejected however long the removal takes.
                BumpVersion(partition);
                tagged = partition.EntriesWithTag(tag);
            }
            finally
            {
                partition.Lock.ExitWriteLock();
            }

            return UnlinkInBatches(partition, tagged);
        }
    }

    /// <summary>
    /// Removes every expired entry, compacts internal queues and drops empty scope partitions.
    /// Hosts that want steady cleanup in read-mostly workloads can call this from a timer.
    /// </summary>
    /// <returns>The number of expired entries removed.</returns>
    public int Compact()
    {
        int expired = DrainExpired(_time.GetTimestamp(), int.MaxValue);
        _eviction.Compact();
        _tenantShares?.Compact();
        _expiry.Compact();

        DropEmptyPartitions();
        return expired;
    }

    // ------------------------------------------------------------------------------------------
    // Internals
    // ------------------------------------------------------------------------------------------

    private CacheLookupResult FindExactSlow(CacheScope scope, string question)
    {
        if (!_partitions.TryGetValue(scope, out Partition? partition))
        {
            // Still reject white-space-only questions consistently, even for unknown scopes.
            if (string.IsNullOrWhiteSpace(question))
            {
                throw WhiteSpaceQuestion(nameof(question));
            }

            return CacheLookupResult.Miss;
        }

        char[]? rented = null;
        Span<char> buffer = question.Length <= InMemoryConstants.Buffers.StackBufferLength
            ? stackalloc char[InMemoryConstants.Buffers.StackBufferLength]
            : (rented = ArrayPool<char>.Shared.Rent(question.Length));
        try
        {
            int length = _normalizer.CanonicalizeInto(question, buffer);
            if (length < 0)
            {
                // Rare: Unicode normalization lengthened the text beyond the buffer.
                string key = _normalizer.Canonicalize(question);
                return key.Length == 0 ? throw WhiteSpaceQuestion(nameof(question)) : LookupExact(partition, key, _time.GetTimestamp());
            }

            if (length == 0)
            {
                throw WhiteSpaceQuestion(nameof(question));
            }

            long now = _time.GetTimestamp();
            partition.Lock.EnterReadLock();
            try
            {
                return !partition.Dead && partition.SpanIndex.TryGetValue(buffer[..length], out int slot)
                    ? HitIfLive(partition.Entries[slot], now)
                    : CacheLookupResult.Miss;
            }
            finally
            {
                partition.Lock.ExitReadLock();
            }
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    private CacheLookupResult LookupExact(Partition partition, string key, long now)
    {
        partition.Lock.EnterReadLock();
        try
        {
            return !partition.Dead && partition.IndexByKey.TryGetValue(key, out int slot)
                ? HitIfLive(partition.Entries[slot], now)
                : CacheLookupResult.Miss;
        }
        finally
        {
            partition.Lock.ExitReadLock();
        }
    }

    private CacheLookupResult HitIfLive(CacheEntry entry, long now)
    {
        if (entry.IsExpired(now))
        {
            return CacheLookupResult.Miss;
        }

        RecordHit(entry);
        return CacheLookupResult.ExactHit(entry);
    }

    private CacheLookupResult FindSimilarCore(CacheScope scope, ReadOnlySpan<float> embedding, float threshold)
    {
        ArgumentNullException.ThrowIfNull(scope);
        float norm = EmbeddingValidator.GetValidatedNorm(embedding, scope.EmbeddingDimensions, nameof(embedding));
        if (!_partitions.TryGetValue(scope, out Partition? partition))
        {
            return CacheLookupResult.Miss;
        }

        long now = _time.GetTimestamp();
        partition.Lock.EnterReadLock();
        try
        {
            if (partition.Dead)
            {
                return CacheLookupResult.Miss;
            }

            if (!partition.Index.TryFindBest(embedding, norm, threshold, partition.ExpiresAt, now, out VectorMatch best))
            {
                return CacheLookupResult.Miss;
            }

            // The index is a plug-in: never trust its answer blindly. A bad slot, an expired entry or a score
            // below the threshold (or NaN) is treated as a miss, so expired entries are never returned.
            if ((uint)best.Slot >= (uint)partition.Entries.Count || !(best.Score >= threshold))
            {
                return CacheLookupResult.Miss;
            }

            CacheEntry entry = partition.Entries[best.Slot];
            if (partition.ExpiresAt[best.Slot] <= now)
            {
                return CacheLookupResult.Miss;
            }

            if (_matchGuard is not null && !_matchGuard.Accept(new MatchCandidate(embedding, entry, best.Score)))
            {
                return CacheLookupResult.Miss;
            }

            RecordHit(entry);
            return CacheLookupResult.SemanticHit(entry, best.Score);
        }
        finally
        {
            partition.Lock.ExitReadLock();
        }
    }

    private void RecordHit(CacheEntry entry)
    {
        // Avoid writing the shared cache line on every hit; only the first hit per eviction pass writes.
        entry.MarkReferenced();
        if (_evictionObservesAccess)
        {
            _eviction.OnAccessed(entry);
        }
    }

    private string CanonicalKeyForStore(string question)
    {
        string key = _normalizer.Canonicalize(question);
        return key.Length != 0 ? key : throw WhiteSpaceQuestion(nameof(question));
    }

    private static ArgumentException WhiteSpaceQuestion(string paramName) =>
        new(InMemoryConstants.Messages.WhiteSpaceQuestion, paramName);

    private TimeSpan? ResolveTimeToLive(TimeSpan? requested, string paramName)
    {
        if (requested is not { } ttl)
        {
            return _defaultTimeToLive;
        }

        if (ttl == Timeout.InfiniteTimeSpan)
        {
            return null;
        }

        return ttl > TimeSpan.Zero
            ? ttl
            : throw new ArgumentOutOfRangeException(paramName, ttl, InMemoryConstants.Messages.TimeToLiveInvalid);
    }

    private static bool ContainsOrdinal(List<string> values, string value)
    {
        foreach (string existing in values)
        {
            if (string.Equals(existing, value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string[] NormalizeTags(IReadOnlyCollection<string>? tags, string paramName)
    {
        if (tags is null || tags.Count == 0)
        {
            return [];
        }

        var unique = new List<string>(Math.Min(tags.Count, CacheEntryOptions.MaxTags));
        foreach (string tag in tags)
        {
            if (string.IsNullOrEmpty(tag) || tag.Length > CacheEntryOptions.MaxTagLength || char.IsWhiteSpace(tag[0]) || char.IsWhiteSpace(tag[^1]))
            {
                throw new ArgumentException(
                    $"Each tag must be 1 to {CacheEntryOptions.MaxTagLength} characters with no leading or trailing white space.", paramName);
            }

            if (!ContainsOrdinal(unique, tag))
            {
                unique.Add(tag);
            }
        }

        return !CacheEntryOptions.HasTooMany(unique)
            ? [.. unique]
            : throw new ArgumentException($"An entry may have at most {CacheEntryOptions.MaxTags} tags.", paramName);
    }

    /// <summary>
    /// Returns the scope's partition, creating it at the scope's absent version if needed. Returns <see langword="null"/>
    /// instead of creating one when <paramref name="expectedVersion"/> is set and differs from that version, because the
    /// store would be rejected anyway and must not leave an empty partition behind.
    /// </summary>
    private Partition? GetOrAddPartition(CacheScope scope, long? expectedVersion)
    {
        if (_partitions.TryGetValue(scope, out Partition? partition))
        {
            return partition;
        }

        lock (_partitionGate)
        {
            if (!_partitions.TryGetValue(scope, out partition))
            {
                long version = Volatile.Read(ref _versionFloor);
                if (_absentVersions.TryGetValue(scope, out long recorded) && recorded > version)
                {
                    version = recorded;
                }

                if (expectedVersion is long expected && expected != version)
                {
                    return null;
                }

                partition = new Partition(_normalizer.KeyComparer, _indexFactory.Create(scope.EmbeddingDimensions), version);
                _partitions[scope] = partition;
                _absentVersions.TryRemove(scope, out _); // after publishing: the partition now carries the version
                Interlocked.Increment(ref _partitionCount);
            }

            return partition;
        }
    }

    /// <summary>
    /// Returns the scope's partition, or, when it has none, invalidates that scope alone by recording a new version
    /// for it (no partition is created, so removals cannot leak empty partitions).
    /// </summary>
    private Partition? TryGetPartitionOrInvalidateAbsent(CacheScope scope)
    {
        if (_partitions.TryGetValue(scope, out Partition? partition))
        {
            return partition;
        }

        lock (_partitionGate)
        {
            if (_partitions.TryGetValue(scope, out partition))
            {
                return partition;
            }

            RecordAbsentVersion(scope, Interlocked.Increment(ref _versionCounter));
            return null;
        }
    }

    /// <summary>Drops partitions that hold no entries. Each drop records the partition's version for its scope so tokens stay safe.</summary>
    private void DropEmptyPartitions()
    {
        foreach (KeyValuePair<CacheScope, Partition> pair in _partitions)
        {
            Partition partition = pair.Value;
            partition.Lock.EnterWriteLock();
            try
            {
                if (partition.Dead || partition.Entries.Count != 0)
                {
                    continue;
                }

                partition.Dead = true;
                lock (_partitionGate)
                {
                    // Record the version before unpublishing, so a recreated partition starts at a version
                    // no lower than any token handed out for this one.
                    RecordAbsentVersion(pair.Key, Volatile.Read(ref partition.Version));
                    if (_partitions.TryRemove(pair))
                    {
                        Interlocked.Decrement(ref _partitionCount);
                    }
                }
            }
            finally
            {
                partition.Lock.ExitWriteLock();
            }
        }
    }

    /// <summary>Sweeps empty partitions once they outnumber entries by more than the slack. Amortized O(1) per write.</summary>
    private void SweepEmptyPartitionsIfMany()
    {
        if (Volatile.Read(ref _partitionCount) <= Volatile.Read(ref _count) + InMemoryConstants.Store.EmptyPartitionSlack
            || Interlocked.CompareExchange(ref _sweeping, 1, 0) != 0)
        {
            return;
        }

        try
        {
            DropEmptyPartitions();
        }
        finally
        {
            Volatile.Write(ref _sweeping, 0);
        }
    }

    private void BumpVersion(Partition partition) =>
        Volatile.Write(ref partition.Version, Interlocked.Increment(ref _versionCounter));

    /// <summary>
    /// Remembers that <paramref name="scope"/>, which has no published partition, is at least at <paramref name="version"/>.
    /// When the record is full, raises the floor past every version handed out so far and clears the record instead.
    /// Caller holds <see cref="_partitionGate"/>.
    /// </summary>
    private void RecordAbsentVersion(CacheScope scope, long version)
    {
        if (version <= Volatile.Read(ref _versionFloor))
        {
            return; // the floor already covers it
        }

        if (_absentVersions.Count >= InMemoryConstants.Store.AbsentScopeVersionCap && !_absentVersions.ContainsKey(scope))
        {
            // Raise the floor before clearing, so a reader that misses a cleared record still sees a high enough floor.
            RaiseFloor(Volatile.Read(ref _versionCounter));
            _absentVersions.Clear();
            return;
        }

        _absentVersions[scope] = version;
    }

    private void RaiseFloor(long version)
    {
        long current = Volatile.Read(ref _versionFloor);
        while (version > current)
        {
            long seen = Interlocked.CompareExchange(ref _versionFloor, version, current);
            if (seen == current)
            {
                return;
            }

            current = seen;
        }
    }

    /// <summary>Unlinks <paramref name="entry"/> if it is still linked in <paramref name="partition"/>. Caller holds the write lock.</summary>
    private bool UnlinkInstance(Partition partition, CacheEntry entry)
    {
        if (entry.IsRemoved
            || !partition.IndexByKey.TryGetValue(entry.CanonicalKey, out int slot)
            || !ReferenceEquals(partition.Entries[slot], entry))
        {
            return false;
        }

        UnlinkAt(partition, slot);
        return true;
    }

    /// <summary>
    /// Unlinks the entries that are still linked, and gives up the write lock now and then, so lookups of the scope can run in between. Each time
    /// it holds the lock it changes the version. Holds no lock on entry.
    /// </summary>
    private int UnlinkInBatches(Partition partition, CacheEntry[] entries)
    {
        int removed = 0;

        // Newest first: those are mostly in the last slots, where a removal moves no other entry.
        int next = entries.Length - 1;
        while (next >= 0)
        {
            partition.Lock.EnterWriteLock();
            try
            {
                if (partition.Dead)
                {
                    return removed; // only an empty partition is dropped, so the rest are gone already
                }

                long start = Stopwatch.GetTimestamp();
                do
                {
                    removed += UnlinkInstance(partition, entries[next--]) ? 1 : 0;
                }
                while (next >= 0 && Stopwatch.GetElapsedTime(start) < InMemoryConstants.Store.MaxRemovalHold);

                BumpVersion(partition);
            }
            finally
            {
                partition.Lock.ExitWriteLock();
            }

            partition.LetWaitingReadersIn();
        }

        return removed;
    }

    /// <summary>Removes the entry at <paramref name="slot"/> with a swap-remove. Caller holds the write lock.</summary>
    private void UnlinkAt(Partition partition, int slot)
    {
        CacheEntry entry = partition.Entries[slot];
        partition.RemoveAt(slot);
        MarkUnlinked(entry);
    }

    /// <summary>Marks an entry removed and refunds it. Caller holds the write lock and has already detached it from the partition.</summary>
    private void MarkUnlinked(CacheEntry entry)
    {
        Volatile.Write(ref entry.Removed, 1);
        entry.ReleaseTracking();
        _byId.TryRemove(new KeyValuePair<Guid, CacheEntry>(entry.Id, entry));
        Interlocked.Add(ref _bytes, -entry.EstimatedBytes);
        Interlocked.Decrement(ref _count);
        _tenantShares?.Remove(entry);
    }

    /// <summary>Adds a new entry to the eviction policy and, if it expires, the expiry tracker. Caller holds the partition write lock.</summary>
    private void Enqueue(CacheEntry entry)
    {
        int liveCount = Volatile.Read(ref _count);
        _eviction.OnAdded(entry, liveCount);
        if (entry.ExpiresAtTimestamp != long.MaxValue)
        {
            _expiry.Add(entry, liveCount);
        }
    }

    /// <summary>Physically removes up to <paramref name="max"/> entries that expired by <paramref name="now"/>. Holds no lock on entry.</summary>
    private int DrainExpired(long now, int max)
    {
        int removed = 0;
        while (removed < max)
        {
            if (!_expiry.TryTakeExpired(now, out CacheEntry? victim))
            {
                break;
            }

            if (victim is null || victim.IsRemoved || !_partitions.TryGetValue(victim.Scope, out Partition? partition))
            {
                continue;
            }

            partition.Lock.EnterWriteLock();
            try
            {
                if (!partition.Dead && UnlinkInstance(partition, victim))
                {
                    removed++;
                }
            }
            finally
            {
                partition.Lock.ExitWriteLock();
            }
        }

        return removed;
    }

    private bool OverBudget(TenantUsage? tenant) =>
        tenant is not null
            ? tenant.IsOverShare
            : (_maxEntries is int maxEntries && (_tenantShares?.EntriesWithinShares ?? Volatile.Read(ref _count)) > maxEntries)
                || (_maxBytes is long maxBytes && (_tenantShares?.BytesWithinShares ?? Volatile.Read(ref _bytes)) > maxBytes);

    /// <summary>
    /// Evicts with the eviction policy until the store is within its limits. With a <paramref name="tenant"/>, evicts only entries of
    /// that tenant instead, with second-chance CLOCK, until it is within its share. <paramref name="justStored"/> is passed over
    /// once, so a store does not evict its own entry while older entries hold reprieves. Holds no lock on entry.
    /// </summary>
    private void EvictUntilWithinBudget(CacheEntry? justStored, TenantUsage? tenant)
    {
        if (!OverBudget(tenant))
        {
            return;
        }

        DrainExpired(_time.GetTimestamp(), int.MaxValue);
        IEvictionPolicy policy = tenant?.Clock ?? _eviction;
        int liveCount = tenant?.Count ?? Volatile.Read(ref _count);
        int reprieveBudget = liveCount + InMemoryConstants.Store.EvictionReprieveSlack;

        // A policy may keep returning victims that are already gone or belong to another store. Skipping them
        // is cheap, but an unbounded run of them would spin the writer forever, so give up after a generous bound.
        int futile = 0;
        int futileLimit = (2 * (liveCount + 1)) + InMemoryConstants.Store.FutileSlack;
        while (OverBudget(tenant))
        {
            if (!policy.TryTakeVictim(ref justStored, ref reprieveBudget, out CacheEntry? victim))
            {
                return;
            }

            bool unlinked = false;
            if (_partitions.TryGetValue(victim.Scope, out Partition? partition))
            {
                partition.Lock.EnterWriteLock();
                try
                {
                    if (!partition.Dead)
                    {
                        unlinked = UnlinkInstance(partition, victim);
                    }
                }
                finally
                {
                    partition.Lock.ExitWriteLock();
                }
            }

            if (unlinked)
            {
                futile = 0;
            }
            else if (++futile > futileLimit)
            {
                return;
            }
        }
    }

    /// <summary>Checks internal consistency. For tests; call only when no other thread is using the cache.</summary>
    internal void ValidateInvariants()
    {
        long bytes = 0;
        int count = 0;
        foreach (Partition partition in _partitions.Values)
        {
            partition.ValidateAlignment();
            if (partition.IndexByKey.Count != partition.Entries.Count)
            {
                throw new InvalidOperationException(InMemoryConstants.Messages.IndexAndEntrySizesDiffer);
            }

            for (int i = 0; i < partition.Entries.Count; i++)
            {
                CacheEntry entry = partition.Entries[i];
                if (entry.IsRemoved || partition.IndexByKey[entry.CanonicalKey] != i || !_byId.TryGetValue(entry.Id, out CacheEntry? byId) || !ReferenceEquals(byId, entry))
                {
                    throw new InvalidOperationException(InMemoryConstants.Messages.LinkedEntryInconsistent);
                }

                bytes += entry.EstimatedBytes;
                count++;
            }
        }

        if (count != Volatile.Read(ref _count) || bytes != Volatile.Read(ref _bytes) || count != _byId.Count)
        {
            throw new InvalidOperationException($"Counters drifted: count {Volatile.Read(ref _count)} vs {count}, bytes {Volatile.Read(ref _bytes)} vs {bytes}, ids {_byId.Count}.");
        }

        _tenantShares?.Validate(_byId.Values);

        if (_absentVersions.Count > InMemoryConstants.Store.AbsentScopeVersionCap)
        {
            throw new InvalidOperationException(InMemoryConstants.Messages.AbsentVersionsOverCap);
        }

        foreach (CacheScope scope in _absentVersions.Keys)
        {
            if (_partitions.ContainsKey(scope))
            {
                throw new InvalidOperationException(InMemoryConstants.Messages.AbsentVersionForPublishedPartition);
            }
        }
    }

    /// <summary>Gets the expiry heap length, including removed entries awaiting cleanup. For tests.</summary>
    internal int ExpiryHeapLength => _expiry.Length;

    /// <summary>Gets the number of scope partitions, including empty ones. For tests.</summary>
    internal int PartitionCount => Volatile.Read(ref _partitionCount);

    /// <summary>Gets the number of tenants with accounting for <see cref="InMemoryStoreOptions.MaxTenantShare"/>. For tests.</summary>
    internal int TrackedTenantCount => _tenantShares?.TenantCount ?? 0;

    /// <summary>Returns whether the current thread holds any engine lock. For tests that check no user code runs under a lock.</summary>
    internal bool IsAnyLockHeldByCurrentThread()
    {
        if ((_eviction is ClockEvictionPolicy clock && clock.IsLockHeldByCurrentThread) || _expiry.IsLockHeldByCurrentThread || _partitionGate.IsHeldByCurrentThread
            || _tenantShares?.IsAnyLockHeldByCurrentThread() == true)
        {
            return true;
        }

        foreach (Partition partition in _partitions.Values)
        {
            if (partition.Lock.IsReadLockHeld || partition.Lock.IsWriteLockHeld)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Gets the eviction policy's tracked length, including removed entries awaiting cleanup. For tests.</summary>
    internal int EvictionQueueLength => _eviction.Length;
}
