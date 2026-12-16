using System.Buffers;
using System.Collections.Concurrent;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;

namespace InMemorySemanticCache;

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
/// All members are safe to call from many threads at once. Lookups do not wait for each other
/// (they share a per-scope reader lock) and allocate nothing, except when a question contains
/// decomposed Unicode (for example an accent typed as a separate combining mark), which needs a small
/// buffer to compose. Entries can expire (<see cref="SemanticCacheOptions.TimeToLive"/>), and the cache
/// can be bounded by entry count and estimated bytes; when full, it evicts entries in insertion
/// order, giving entries that were hit since the last pass a second chance. Under concurrent writes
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
/// var cache = new SemanticCache(new SemanticCacheOptions { SimilarityThreshold = 0.9f });
/// cache.Store(scope, "How do I return an item?", new CachedResponse("Use the returns portal."), questionVector);
///
/// CacheLookupResult result = cache.FindExact(scope, "Can I send my purchase back?");
/// if (!result.IsHit)
/// {
///     result = cache.FindSimilar(scope, paraphraseVector);
/// }
/// </code>
/// </example>
public sealed class SemanticCache
{
    // Concurrency model
    // -----------------
    // * Each partition has a ReaderWriterLockSlim: lookups take the read lock, mutations the write lock.
    // * Lock order: a partition lock may be held while taking _queueLock, _heapLock, _partitionGate or
    //   concurrent dictionary internals. A partition lock is never taken while holding one of those leaf
    //   locks, and a thread never holds two partition locks. Eviction and expiry pop under the leaf lock,
    //   release it, then take the partition lock.
    // * _partitionGate makes "read the version floor and publish a new partition" atomic with "raise the
    //   floor and unpublish a dropped partition", so a partition can never be published with a version
    //   below a token that was already invalidated.
    // * No user code runs under any lock. TimeProvider is only called with no lock held.
    // * Exactly one thread unlinks an entry (setting Removed under the partition write lock), and only
    //   that thread refunds its bytes, decrements the count and removes it from the id index.

    /// <summary>Scores this close to 1 are reported as exactly 1 (absorbs float rounding).</summary>
    private const float NearIdenticalTolerance = 1e-5f;

    /// <summary>Expired entries a single write removes before returning.</summary>
    internal const int DrainPerWrite = 64;

    /// <summary>Empty partitions tolerated beyond the entry count before a write sweeps them.</summary>
    internal const int EmptyPartitionSlack = 1024;

    private readonly TimeProvider _time;
    private readonly ExactMatchMode _exactMatch;
    private readonly StringComparer _keyComparer;
    private readonly TimeSpan? _defaultTimeToLive;
    private readonly int? _maxEntries;
    private readonly long? _maxBytes;
    private readonly long? _maxEntryBytes;

    private readonly ConcurrentDictionary<CacheScope, Partition> _partitions = new();
    private readonly ConcurrentDictionary<Guid, CacheEntry> _byId = new();

    private long _bytes;
    private int _count;
    private long _versionCounter;
    private long _versionFloor;
    private int _partitionCount;
    private int _sweeping;

    private readonly Lock _partitionGate = new();

    private readonly Lock _queueLock = new();
    private Queue<CacheEntry> _clock = new();

    private readonly Lock _heapLock = new();
    private PriorityQueue<CacheEntry, long> _expiry = new();

    /// <summary>Initializes a new instance of the <see cref="SemanticCache"/> class.</summary>
    /// <param name="options">The cache configuration. Values are copied; later changes have no effect.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><see cref="SemanticCacheOptions.MaxEntryBytes"/> exceeds <see cref="SemanticCacheOptions.MaxBytes"/>.</exception>
    public SemanticCache(SemanticCacheOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxEntryBytes is long entryCap && options.MaxBytes is long totalCap && entryCap > totalCap)
        {
            throw new ArgumentException("MaxEntryBytes must not exceed MaxBytes.", nameof(options));
        }

        SimilarityThreshold = options.SimilarityThreshold;
        _exactMatch = options.ExactMatch;
        _keyComparer = _exactMatch == ExactMatchMode.NormalizedIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        _defaultTimeToLive = options.TimeToLive == Timeout.InfiniteTimeSpan ? null : options.TimeToLive;
        _maxEntries = options.MaxEntries;
        _maxBytes = options.MaxBytes;
        _maxEntryBytes = options.MaxEntryBytes ?? options.MaxBytes;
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
    /// <see cref="SemanticCacheOptions.MaxEntries"/>.
    /// </summary>
    public int Count => Volatile.Read(ref _count);

    /// <summary>Gets the estimated bytes held across all scopes, as counted against <see cref="SemanticCacheOptions.MaxBytes"/>.</summary>
    public long EstimatedBytes => Volatile.Read(ref _bytes);

    // ------------------------------------------------------------------------------------------
    // Writes
    // ------------------------------------------------------------------------------------------

    /// <summary>
    /// Stores an answer for a question in a scope, replacing any entry in the same scope with the
    /// same question (compared according to <see cref="SemanticCacheOptions.ExactMatch"/>).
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
            throw new ArgumentException("Store cannot report a stale scope. Use TryStore with ExpectedScopeVersion.", nameof(options));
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
        float[] vector = Embeddings.CreateNormalizedCopy(embedding, scope.EmbeddingDimensions, nameof(embedding));
        string canonicalKey = CanonicalKeyForStore(question);
        string[] tags = NormalizeTags(options?.Tags);
        TimeSpan? timeToLive = ResolveTimeToLive(options?.TimeToLive);

        long now = _time.GetTimestamp();
        long expiresAtTimestamp = long.MaxValue;
        DateTimeOffset? expiresAt = null;
        if (timeToLive is { } ttl)
        {
            long delta = (long)Int128.Min((Int128)ttl.Ticks * _time.TimestampFrequency / TimeSpan.TicksPerSecond, long.MaxValue);
            if (now <= long.MaxValue - delta - 1)
            {
                expiresAtTimestamp = now + delta;
                DateTimeOffset utcNow = _time.GetUtcNow();
                expiresAt = ttl < DateTimeOffset.MaxValue - utcNow ? utcNow + ttl : DateTimeOffset.MaxValue;
            }

            // Otherwise the lifetime is beyond the clock's range, which is the same as never expiring.
        }

        long bytes = CacheSizeEstimator.EstimateEntryBytes(question, canonicalKey, response.Text, vector.Length, tags, expiresAtTimestamp != long.MaxValue);
        if (_maxEntryBytes is long cap && bytes > cap)
        {
            return new StoreResult(StoreStatus.RejectedTooLarge, null, bytes);
        }

        var entry = new CacheEntry(Guid.CreateVersion7(), scope, question, canonicalKey, response, vector, tags, expiresAtTimestamp, expiresAt, bytes);

        bool replaced;
        while (true)
        {
            Partition partition = GetOrAddPartition(scope);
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
                    MarkUnlinked(old);
                    partition.Entries[slot] = entry;
                    replaced = true;
                }
                else
                {
                    slot = partition.Entries.Count;
                    partition.Entries.Add(entry);
                }

                // Under case-insensitive matching the dictionary may keep the first spelling as its key;
                // lookups and removals compare case-insensitively, so that is harmless.
                _byId[entry.Id] = entry;
                Interlocked.Add(ref _bytes, bytes);
                Interlocked.Increment(ref _count);
                Enqueue(entry);
                break;
            }
            finally
            {
                partition.Lock.ExitWriteLock();
            }
        }

        DrainExpired(now, DrainPerWrite);
        EvictUntilWithinBudget(entry);
        SweepEmptyPartitionsIfMany();
        return new StoreResult(replaced ? StoreStatus.Replaced : StoreStatus.Stored, entry, bytes);
    }

    // ------------------------------------------------------------------------------------------
    // Lookups
    // ------------------------------------------------------------------------------------------

    /// <summary>
    /// Finds the live entry in a scope whose question matches <paramref name="question"/> (compared
    /// according to <see cref="SemanticCacheOptions.ExactMatch"/>). No embedding is required.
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

        if (_exactMatch == ExactMatchMode.Ordinal || QuestionKey.IsCanonical(question))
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
            throw new ArgumentOutOfRangeException(nameof(threshold), threshold, "The similarity threshold must be greater than 0 and at most 1.");
        }

        return FindSimilarCore(scope, embedding, threshold);
    }

    // ------------------------------------------------------------------------------------------
    // Invalidation
    // ------------------------------------------------------------------------------------------

    /// <summary>
    /// Gets a token that changes whenever <paramref name="scope"/> is invalidated by
    /// <see cref="RemoveScope"/>, <see cref="RemoveByTag"/> or a successful <see cref="Remove"/>.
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
        return _partitions.TryGetValue(scope, out Partition? partition)
            ? Volatile.Read(ref partition.Version)
            : Volatile.Read(ref _versionFloor);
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
                foreach (CacheEntry entry in CollectionsMarshal.AsSpan(partition.Entries))
                {
                    MarkUnlinked(entry);
                }

                partition.Entries.Clear();
                partition.IndexByKey.Clear();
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
    /// Removes the entries in <paramref name="scope"/> that carry <paramref name="tag"/> (ordinal), and
    /// changes the scope's version even when none match, because a late store may carry the tag.
    /// Never touches other scopes.
    /// </summary>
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

            partition.Lock.EnterWriteLock();
            try
            {
                if (partition.Dead)
                {
                    continue;
                }

                int removed = 0;
                for (int i = partition.Entries.Count - 1; i >= 0; i--)
                {
                    if (Array.IndexOf(partition.Entries[i].TagArray, tag) >= 0)
                    {
                        UnlinkAt(partition, i);
                        removed++;
                    }
                }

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
    /// Removes every expired entry, compacts internal queues and drops empty scope partitions.
    /// Hosts that want steady cleanup in read-mostly workloads can call this from a timer.
    /// </summary>
    /// <returns>The number of expired entries removed.</returns>
    public int Compact()
    {
        int expired = DrainExpired(_time.GetTimestamp(), int.MaxValue);

        lock (_queueLock)
        {
            _clock = RebuildClock(_clock);
        }

        lock (_heapLock)
        {
            _expiry = RebuildExpiry(_expiry);
        }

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
        Span<char> buffer = question.Length <= QuestionKey.StackBufferLength
            ? stackalloc char[QuestionKey.StackBufferLength]
            : (rented = ArrayPool<char>.Shared.Rent(question.Length));
        try
        {
            int length = QuestionKey.CanonicalizeInto(question, buffer);
            if (length < 0)
            {
                // Rare: Unicode normalization lengthened the text beyond the buffer.
                string key = QuestionKey.Canonicalize(question);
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

    private static CacheLookupResult LookupExact(Partition partition, string key, long now)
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

    private static CacheLookupResult HitIfLive(CacheEntry entry, long now)
    {
        if (entry.IsExpired(now))
        {
            return CacheLookupResult.Miss;
        }

        MarkReferenced(entry);
        return CacheLookupResult.Exact(entry);
    }

    private CacheLookupResult FindSimilarCore(CacheScope scope, ReadOnlySpan<float> embedding, float threshold)
    {
        ArgumentNullException.ThrowIfNull(scope);
        float norm = Embeddings.GetValidatedNorm(embedding, scope.EmbeddingDimensions, nameof(embedding));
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

            OnSimilarScanForTests?.Invoke(scope);

            // Stored vectors are unit length, so the dot product is the cosine similarity scaled by
            // the query norm, a positive constant. Ranking by the raw dot product avoids normalizing
            // the query and keeps this loop free of allocations. Expiry is checked only for entries
            // that would become the best candidate.
            CacheEntry? best = null;
            float bestDot = float.NegativeInfinity;
            foreach (CacheEntry entry in CollectionsMarshal.AsSpan(partition.Entries))
            {
                float dot = TensorPrimitives.Dot(embedding, entry.Vector);
                if (dot > bestDot && !entry.IsExpired(now))
                {
                    bestDot = dot;
                    best = entry;
                }
            }

            if (best is null)
            {
                return CacheLookupResult.Miss;
            }

            // Rounding moves the score of an identical vector fractionally above or below 1.
            float similarity = bestDot / norm;
            if (similarity >= 1f - NearIdenticalTolerance)
            {
                similarity = 1f;
            }
            else if (similarity < -1f)
            {
                similarity = -1f;
            }

            if (similarity < threshold)
            {
                return CacheLookupResult.Miss;
            }

            MarkReferenced(best);
            return CacheLookupResult.Semantic(best, similarity);
        }
        finally
        {
            partition.Lock.ExitReadLock();
        }
    }

    private static void MarkReferenced(CacheEntry entry)
    {
        // Avoid writing the shared cache line on every hit; only the first hit per eviction pass writes.
        if (Volatile.Read(ref entry.Referenced) == 0)
        {
            Volatile.Write(ref entry.Referenced, 1);
        }
    }

    private string CanonicalKeyForStore(string question)
    {
        if (_exactMatch == ExactMatchMode.Ordinal)
        {
            return question;
        }

        string key = QuestionKey.Canonicalize(question);
        return key.Length != 0 ? key : throw WhiteSpaceQuestion(nameof(question));
    }

    private static ArgumentException WhiteSpaceQuestion(string paramName) =>
        new("The question must contain a non-white-space character.", paramName);

    private TimeSpan? ResolveTimeToLive(TimeSpan? requested)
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
            : throw new ArgumentOutOfRangeException("options", ttl, "The time to live must be positive or infinite.");
    }

    private static string[] NormalizeTags(IReadOnlyCollection<string>? tags)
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
                    $"Each tag must be 1 to {CacheEntryOptions.MaxTagLength} characters with no leading or trailing white space.", "options");
            }

            if (!unique.Contains(tag, StringComparer.Ordinal))
            {
                unique.Add(tag);
            }
        }

        return unique.Count <= CacheEntryOptions.MaxTags
            ? [.. unique]
            : throw new ArgumentException($"An entry may have at most {CacheEntryOptions.MaxTags} tags.", "options");
    }

    private Partition GetOrAddPartition(CacheScope scope)
    {
        if (_partitions.TryGetValue(scope, out Partition? partition))
        {
            return partition;
        }

        lock (_partitionGate)
        {
            if (!_partitions.TryGetValue(scope, out partition))
            {
                partition = new Partition(_keyComparer, Volatile.Read(ref _versionFloor));
                _partitions[scope] = partition;
                Interlocked.Increment(ref _partitionCount);
            }

            return partition;
        }
    }

    /// <summary>
    /// Returns the scope's partition, or, when it has none, invalidates every absent scope by raising the
    /// version floor (no partition is created, so removals cannot leak empty partitions).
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

            RaiseFloor(Interlocked.Increment(ref _versionCounter));
            return null;
        }
    }

    /// <summary>Drops partitions that hold no entries. Each drop raises the floor so tokens stay safe.</summary>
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
                    // Raise the floor before unpublishing, so a recreated partition starts at a version
                    // no lower than any token handed out for this one.
                    RaiseFloor(Volatile.Read(ref partition.Version));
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
        if (Volatile.Read(ref _partitionCount) <= Volatile.Read(ref _count) + EmptyPartitionSlack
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
        if (Volatile.Read(ref entry.Removed) != 0
            || !partition.IndexByKey.TryGetValue(entry.CanonicalKey, out int slot)
            || !ReferenceEquals(partition.Entries[slot], entry))
        {
            return false;
        }

        UnlinkAt(partition, slot);
        return true;
    }

    /// <summary>Removes the entry at <paramref name="slot"/> with a swap-remove. Caller holds the write lock.</summary>
    private void UnlinkAt(Partition partition, int slot)
    {
        List<CacheEntry> entries = partition.Entries;
        CacheEntry entry = entries[slot];
        int last = entries.Count - 1;
        partition.IndexByKey.Remove(entry.CanonicalKey);
        if (slot != last)
        {
            CacheEntry moved = entries[last];
            entries[slot] = moved;
            partition.IndexByKey[moved.CanonicalKey] = slot;
        }

        entries.RemoveAt(last);
        MarkUnlinked(entry);
    }

    /// <summary>Marks an entry removed and refunds it. Caller holds the write lock and has already detached it from the partition.</summary>
    private void MarkUnlinked(CacheEntry entry)
    {
        Volatile.Write(ref entry.Removed, 1);
        _byId.TryRemove(new KeyValuePair<Guid, CacheEntry>(entry.Id, entry));
        Interlocked.Add(ref _bytes, -entry.EstimatedBytes);
        Interlocked.Decrement(ref _count);
    }

    /// <summary>Adds a new entry to the eviction queue and, if it expires, the expiry heap. Caller holds the partition write lock.</summary>
    private void Enqueue(CacheEntry entry)
    {
        int liveBound = (2 * Volatile.Read(ref _count)) + 1024;
        lock (_queueLock)
        {
            _clock.Enqueue(entry);
            if (_clock.Count > liveBound)
            {
                _clock = RebuildClock(_clock);
            }
        }

        if (entry.ExpiresAtTimestamp != long.MaxValue)
        {
            lock (_heapLock)
            {
                _expiry.Enqueue(entry, entry.ExpiresAtTimestamp);
                if (_expiry.Count > liveBound)
                {
                    _expiry = RebuildExpiry(_expiry);
                }
            }
        }
    }

    private static Queue<CacheEntry> RebuildClock(Queue<CacheEntry> queue)
    {
        var rebuilt = new Queue<CacheEntry>(queue.Count);
        foreach (CacheEntry entry in queue)
        {
            if (Volatile.Read(ref entry.Removed) == 0)
            {
                rebuilt.Enqueue(entry);
            }
        }

        return rebuilt;
    }

    private static PriorityQueue<CacheEntry, long> RebuildExpiry(PriorityQueue<CacheEntry, long> heap)
    {
        var rebuilt = new PriorityQueue<CacheEntry, long>(heap.Count);
        foreach ((CacheEntry entry, long priority) in heap.UnorderedItems)
        {
            if (Volatile.Read(ref entry.Removed) == 0)
            {
                rebuilt.Enqueue(entry, priority);
            }
        }

        return rebuilt;
    }

    /// <summary>Physically removes up to <paramref name="max"/> entries that expired by <paramref name="now"/>. Holds no lock on entry.</summary>
    private int DrainExpired(long now, int max)
    {
        int removed = 0;
        while (removed < max)
        {
            CacheEntry? victim;
            lock (_heapLock)
            {
                if (!_expiry.TryPeek(out victim, out long expiresAt) || expiresAt > now)
                {
                    break;
                }

                _expiry.Dequeue();
            }

            if (Volatile.Read(ref victim.Removed) != 0 || !_partitions.TryGetValue(victim.Scope, out Partition? partition))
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

    private bool OverBudget() =>
        (_maxEntries is int maxEntries && Volatile.Read(ref _count) > maxEntries)
        || (_maxBytes is long maxBytes && Volatile.Read(ref _bytes) > maxBytes);

    /// <summary>
    /// Evicts with second-chance CLOCK until within limits. <paramref name="justStored"/> is passed over
    /// once, so a store does not evict its own entry while older entries hold reprieves. Holds no lock on entry.
    /// </summary>
    private void EvictUntilWithinBudget(CacheEntry? justStored)
    {
        if (!OverBudget())
        {
            return;
        }

        DrainExpired(_time.GetTimestamp(), int.MaxValue);
        int reprieves = 0;
        int maxReprieves = Volatile.Read(ref _count) + 16;
        while (OverBudget())
        {
            CacheEntry? victim;
            lock (_queueLock)
            {
                if (!_clock.TryDequeue(out victim))
                {
                    return; // nothing left to evict; concurrent writers will converge
                }
            }

            if (Volatile.Read(ref victim.Removed) != 0)
            {
                continue;
            }

            if (ReferenceEquals(victim, justStored))
            {
                justStored = null; // pass over it once
                lock (_queueLock)
                {
                    _clock.Enqueue(victim);
                }

                continue;
            }

            if (Volatile.Read(ref victim.Referenced) != 0 && reprieves++ < maxReprieves)
            {
                Volatile.Write(ref victim.Referenced, 0);
                lock (_queueLock)
                {
                    _clock.Enqueue(victim);
                }

                continue;
            }

            if (_partitions.TryGetValue(victim.Scope, out Partition? partition))
            {
                partition.Lock.EnterWriteLock();
                try
                {
                    if (!partition.Dead)
                    {
                        UnlinkInstance(partition, victim);
                    }
                }
                finally
                {
                    partition.Lock.ExitWriteLock();
                }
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
            if (partition.IndexByKey.Count != partition.Entries.Count)
            {
                throw new InvalidOperationException("Index and entry list sizes differ.");
            }

            for (int i = 0; i < partition.Entries.Count; i++)
            {
                CacheEntry entry = partition.Entries[i];
                if (entry.Removed != 0 || partition.IndexByKey[entry.CanonicalKey] != i || !_byId.TryGetValue(entry.Id, out CacheEntry? byId) || !ReferenceEquals(byId, entry))
                {
                    throw new InvalidOperationException("A linked entry is inconsistent with the indexes.");
                }

                bytes += entry.EstimatedBytes;
                count++;
            }
        }

        if (count != Volatile.Read(ref _count) || bytes != Volatile.Read(ref _bytes) || count != _byId.Count)
        {
            throw new InvalidOperationException($"Counters drifted: count {Volatile.Read(ref _count)} vs {count}, bytes {Volatile.Read(ref _bytes)} vs {bytes}, ids {_byId.Count}.");
        }
    }

    /// <summary>Gets the expiry heap length, including removed entries awaiting cleanup. For tests.</summary>
    internal int ExpiryHeapLength
    {
        get
        {
            lock (_heapLock)
            {
                return _expiry.Count;
            }
        }
    }

    /// <summary>Gets the number of scope partitions, including empty ones. For tests.</summary>
    internal int PartitionCount => Volatile.Read(ref _partitionCount);

    /// <summary>Returns whether the current thread holds any engine lock. For tests that check no user code runs under a lock.</summary>
    internal bool IsAnyLockHeldByCurrentThread()
    {
        if (_queueLock.IsHeldByCurrentThread || _heapLock.IsHeldByCurrentThread || _partitionGate.IsHeldByCurrentThread)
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

    /// <summary>Invoked inside the read lock during <see cref="FindSimilar(CacheScope, ReadOnlySpan{float})"/>. For tests.</summary>
    internal Action<CacheScope>? OnSimilarScanForTests;

    /// <summary>Gets the eviction queue length, including removed entries awaiting cleanup. For tests.</summary>
    internal int EvictionQueueLength
    {
        get
        {
            lock (_queueLock)
            {
                return _clock.Count;
            }
        }
    }

    /// <summary>The entries of one scope: an exact-match index and a dense list for scans.</summary>
    private sealed class Partition
    {
        public readonly ReaderWriterLockSlim Lock = new(LockRecursionPolicy.NoRecursion);
        public readonly Dictionary<string, int> IndexByKey;
        public readonly Dictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> SpanIndex;
        public readonly List<CacheEntry> Entries = [];
        public long Version;
        public bool Dead;

        public Partition(StringComparer comparer, long version)
        {
            IndexByKey = new Dictionary<string, int>(comparer);
            SpanIndex = IndexByKey.GetAlternateLookup<ReadOnlySpan<char>>();
            Version = version;
        }
    }
}
