using Semdis.Abstractions.Interfaces;

namespace Semdis.InMemory.Sizing;

/// <summary>
/// Adds the memory a vector index keeps for each vector (<see cref="IVectorIndexFactory.EstimateBytesPerVector"/>) to another estimator's
/// result, so it counts against the byte limits. The <c>Semdis</c> package applies it by itself; use it when you build an <see cref="InMemoryStore"/> by hand.
/// </summary>
/// <param name="inner">Estimates the entry.</param>
/// <param name="indexFactory">Creates the store's vector indexes.</param>
public class IndexAwareSizeEstimator(ISizeEstimator inner, IVectorIndexFactory indexFactory) : ISizeEstimator
{
    /// <inheritdoc/>
    /// <remarks>A sum too large for a <see cref="long"/> gives <see cref="long.MaxValue"/>, never a negative size that would pass the byte limits.</remarks>
    public long Estimate(string question, string canonicalKey, string response, int dimensions, string[] tags, bool hasExpiry)
    {
        long entry = inner.Estimate(question, canonicalKey, response, dimensions, tags, hasExpiry);
        long index = Math.Max(0, indexFactory.EstimateBytesPerVector(dimensions));
        return entry > long.MaxValue - index ? long.MaxValue : entry + index;
    }
}
