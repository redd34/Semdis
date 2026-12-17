using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;

namespace Semdis.Abstractions.Matching;

/// <summary>The best semantic match of a lookup, offered to an <see cref="IMatchGuard"/>.</summary>
/// <param name="query">The query embedding as supplied by the caller (not normalized).</param>
/// <param name="entry">The candidate entry.</param>
/// <param name="score">The cosine similarity, already at or above the threshold.</param>
public readonly ref struct MatchCandidate(ReadOnlySpan<float> query, CacheEntry entry, float score)
{
    /// <summary>Gets the query embedding.</summary>
    public ReadOnlySpan<float> Query { get; } = query;

    /// <summary>Gets the candidate entry.</summary>
    public CacheEntry Entry { get; } = entry;

    /// <summary>Gets the cosine similarity.</summary>
    public float Score { get; } = score;
}
