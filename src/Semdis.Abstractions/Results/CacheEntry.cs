using System.Collections.ObjectModel;
using Semdis.Abstractions.Scoping;

namespace Semdis.Abstractions.Results;

/// <summary>
/// An immutable question, answer and embedding stored in one cache scope.
/// </summary>
/// <remarks>
/// Entries are created by the store that holds them. The embedding is a private,
/// unit-length copy of the vector supplied when the entry was stored, so later changes to the
/// caller's buffer cannot affect the cache.
/// </remarks>
public sealed class CacheEntry
{
    private readonly float[] _embedding;
    private readonly string[] _tags;
    private readonly ReadOnlyCollection<string> _tagView;

    // Mutable bookkeeping owned by InMemoryStore. Not visible to callers.
    private int _referenced;   // eviction hint (CLOCK second-chance bit): set on hit, cleared by the eviction policy
    internal int Removed;      // set to 1 exactly once, under the partition write lock, when unlinked

    /// <summary>Initializes a new instance of the <see cref="CacheEntry"/> class. Stores call this; providers use it to build entries.</summary>
    /// <param name="id">The entry id.</param>
    /// <param name="scope">The scope.</param>
    /// <param name="question">The question as stored.</param>
    /// <param name="canonicalKey">The exact-match key.</param>
    /// <param name="response">The answer.</param>
    /// <param name="normalizedEmbedding">A private unit-length vector.</param>
    /// <param name="tags">The tags.</param>
    /// <param name="expiresAtTimestamp">The monotonic expiry timestamp, or <see cref="long.MaxValue"/>.</param>
    /// <param name="expiresAt">The display expiry.</param>
    /// <param name="estimatedBytes">The estimated size.</param>
    public CacheEntry(
        Guid id,
        CacheScope scope,
        string question,
        string canonicalKey,
        CachedResponse response,
        float[] normalizedEmbedding,
        string[] tags,
        long expiresAtTimestamp,
        DateTimeOffset? expiresAt,
        long estimatedBytes)
    {
        Id = id;
        Scope = scope;
        Question = question;
        CanonicalKey = canonicalKey;
        Response = response;
        _embedding = normalizedEmbedding;
        _tags = tags;
        _tagView = tags.Length == 0 ? ReadOnlyCollection<string>.Empty : new ReadOnlyCollection<string>(tags);
        ExpiresAtTimestamp = expiresAtTimestamp;
        ExpiresAt = expiresAt;
        EstimatedBytes = estimatedBytes;
    }

    /// <summary>Gets a value indicating whether a hit has marked this entry since the eviction policy last cleared the hint.</summary>
    public bool IsReferenced => Volatile.Read(ref _referenced) != 0;

    /// <summary>Gets a value indicating whether the store has unlinked this entry. Eviction policies should skip such entries.</summary>
    public bool IsRemoved => Volatile.Read(ref Removed) != 0;

    /// <summary>Sets the eviction hint. Wait-free; writes only when the hint is not already set.</summary>
    public void MarkReferenced()
    {
        if (Volatile.Read(ref _referenced) == 0)
        {
            Volatile.Write(ref _referenced, 1);
        }
    }

    /// <summary>Clears the eviction hint.</summary>
    /// <returns><see langword="true"/> if the hint was set.</returns>
    public bool TryClearReferenced() => Interlocked.Exchange(ref _referenced, 0) != 0;

    /// <summary>Gets the unique identifier assigned to this entry when it was stored.</summary>
    public Guid Id { get; }

    /// <summary>Gets the scope that the entry belongs to.</summary>
    public CacheScope Scope { get; }

    /// <summary>Gets the question text, exactly as it was stored.</summary>
    public string Question { get; }

    /// <summary>Gets the cached answer.</summary>
    public CachedResponse Response { get; }

    /// <summary>Gets a read-only view of the stored embedding, normalized to unit length.</summary>
    public ReadOnlySpan<float> Embedding => _embedding;

    /// <summary>Gets the entry's tags, or an empty list when it has none.</summary>
    public IReadOnlyList<string> Tags => _tagView;

    /// <summary>
    /// Gets when the entry expires, or <see langword="null"/> if it never does. For display only:
    /// expiry is decided with the cache's monotonic clock, so wall-clock changes do not affect it.
    /// </summary>
    public DateTimeOffset? ExpiresAt { get; }

    /// <summary>
    /// Gets the estimated memory this entry costs, including its share of the cache's indexes, as
    /// counted against the store's byte budget.
    /// </summary>
    public long EstimatedBytes { get; }

    /// <summary>Gets the exact-match key (the canonical question for normalized modes).</summary>
    internal string CanonicalKey { get; }

    /// <summary>Gets the monotonic expiry timestamp, or <see cref="long.MaxValue"/> if the entry never expires.</summary>
    internal long ExpiresAtTimestamp { get; }

    /// <summary>Gets the stored unit-length vector without wrapping it, for the search loop.</summary>
    internal float[] Vector => _embedding;

    /// <summary>Gets the tags array without wrapping it.</summary>
    internal string[] TagArray => _tags;

    internal bool IsExpired(long now) => now >= ExpiresAtTimestamp;
}
