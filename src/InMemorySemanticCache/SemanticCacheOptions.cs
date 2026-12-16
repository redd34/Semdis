namespace InMemorySemanticCache;

/// <summary>
/// Configures a <see cref="SemanticCache"/>.
/// </summary>
public sealed class SemanticCacheOptions
{
    /// <summary>
    /// Gets the minimum cosine similarity, greater than <c>0</c> and at most <c>1</c>, that the
    /// nearest entry must reach for a semantic lookup to hit. The comparison is inclusive.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Scores within <c>1e-5</c> of <c>1</c> are treated as exactly <c>1</c> to absorb
    /// floating-point rounding, so a threshold of <c>1</c> matches vectors with the same direction.
    /// </para>
    /// <para>
    /// There is no default: an appropriate threshold depends on the embedding model and on the
    /// workload, and must be chosen deliberately.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value is not a finite number greater than <c>0</c> and at most <c>1</c>.
    /// </exception>
    public required float SimilarityThreshold
    {
        get;
        init
        {
            if (!(value > 0f && value <= 1f))
            {
                throw new ArgumentOutOfRangeException(nameof(SimilarityThreshold), value, "The similarity threshold must be greater than 0 and at most 1.");
            }

            field = value;
        }
    }
}
