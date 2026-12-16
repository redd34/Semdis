using System.Collections.ObjectModel;

namespace InMemorySemanticCache;

/// <summary>
/// An immutable question, answer and embedding stored in one cache scope.
/// </summary>
/// <remarks>
/// Entries are created only by <see cref="SemanticCache"/>. The embedding is a private,
/// unit-length copy of the vector supplied when the entry was stored, so later changes to the
/// caller's buffer cannot affect the cache.
/// </remarks>
public sealed class CacheEntry
{
    private readonly float[] _embedding;
    private readonly string[] _tags;
    private readonly ReadOnlyCollection<string> _tagView;

    // Mutable bookkeeping owned by SemanticCache. Not visible to callers.
    internal int Referenced;   // CLOCK second-chance bit: set on hit, cleared by eviction
    internal int Removed;      // set to 1 exactly once, under the partition write lock, when unlinked

    internal CacheEntry(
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
    /// counted against <see cref="SemanticCacheOptions.MaxBytes"/>.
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
