namespace Semdis.InMemory.Interfaces;

/// <summary>
/// Scores one stored unit vector against a query. Implemented by a struct and used as a generic
/// argument so the JIT specializes and inlines the call into the scan loop.
/// </summary>
public interface ISimilarityScorer
{
    /// <summary>Gets the raw ranking score of <paramref name="unitVector"/> for <paramref name="query"/>.</summary>
    /// <param name="query">The query, not necessarily unit length.</param>
    /// <param name="unitVector">A stored unit-length vector.</param>
    /// <returns>A score that ranks like cosine similarity (scaled by the query norm).</returns>
    static abstract float Score(ReadOnlySpan<float> query, float[] unitVector);

    /// <summary>Converts the best raw score to the reported similarity.</summary>
    /// <param name="bestRawScore">The highest raw score.</param>
    /// <param name="queryNorm">The Euclidean norm of the query.</param>
    /// <returns>The similarity in <c>[-1, 1]</c>.</returns>
    static abstract float Finish(float bestRawScore, float queryNorm);
}
