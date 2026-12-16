using System.Diagnostics.CodeAnalysis;

namespace InMemorySemanticCache;

/// <summary>
/// The outcome of a cache lookup.
/// </summary>
/// <remarks>
/// The <see langword="default"/> value represents a miss.
/// </remarks>
public readonly struct CacheLookupResult
{
    private CacheLookupResult(CacheEntry entry, CacheMatchKind matchKind, float similarity)
    {
        Entry = entry;
        MatchKind = matchKind;
        Similarity = similarity;
    }

    /// <summary>Gets a result that represents a miss.</summary>
    public static CacheLookupResult Miss => default;

    /// <summary>Gets the matched entry, or <see langword="null"/> on a miss.</summary>
    public CacheEntry? Entry { get; }

    /// <summary>Gets how the lookup was satisfied.</summary>
    public CacheMatchKind MatchKind { get; }

    /// <summary>
    /// Gets the cosine similarity between the query and the matched entry: <c>1</c> for an exact
    /// match, the measured score (between the threshold and <c>1</c>) for a semantic match, and
    /// <c>0</c> on a miss. Semantic scores within <c>1e-5</c> of <c>1</c> are reported as
    /// exactly <c>1</c>.
    /// </summary>
    public float Similarity { get; }

    /// <summary>Gets a value indicating whether the lookup found an entry.</summary>
    [MemberNotNullWhen(true, nameof(Entry))]
    public bool IsHit => Entry is not null;

    internal static CacheLookupResult Exact(CacheEntry entry) => new(entry, CacheMatchKind.Exact, 1f);

    internal static CacheLookupResult Semantic(CacheEntry entry, float similarity) => new(entry, CacheMatchKind.Semantic, similarity);
}
