using Semdis.Abstractions.Interfaces;
using Semdis.InMemory.Sizing;

namespace Semdis.InMemory;

/// <summary>Replaceable parts of an <see cref="InMemoryStore"/>. A <see langword="null"/> member selects the default.</summary>
public sealed record InMemoryStoreComponents
{
    /// <summary>Gets the question normalizer. The default follows <see cref="InMemoryStoreOptions.ExactMatch"/>.</summary>
    public IQuestionNormalizer? Normalizer { get; init; }

    /// <summary>Gets the per-partition vector index factory. The default is a flat SIMD scan.</summary>
    public IVectorIndexFactory? VectorIndexFactory { get; init; }

    /// <summary>Gets the guard applied to the winning semantic candidate. The default accepts every candidate.</summary>
    public IMatchGuard? MatchGuard { get; init; }

    /// <summary>Gets the eviction policy instance (one per store). The default is CLOCK.</summary>
    public IEvictionPolicy? EvictionPolicy { get; init; }

    /// <summary>Gets the size estimator. The default is <see cref="DefaultSizeEstimator"/>.</summary>
    public ISizeEstimator? SizeEstimator { get; init; }
}
