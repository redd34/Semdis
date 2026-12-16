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

    internal CacheEntry(Guid id, CacheScope scope, string question, CachedResponse response, float[] normalizedEmbedding)
    {
        Id = id;
        Scope = scope;
        Question = question;
        Response = response;
        _embedding = normalizedEmbedding;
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

    /// <summary>Gets the stored unit-length vector without wrapping it, for the search loop.</summary>
    internal float[] Vector => _embedding;
}
