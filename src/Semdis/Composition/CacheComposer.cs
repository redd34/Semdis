using Semdis.Abstractions.Interfaces;
using Semdis.Embeddings;
using Semdis.InMemory;
using Semdis.InMemory.Interfaces;
using Semdis.Interfaces;

namespace Semdis.Composition;

/// <summary>The single composition root: both the DI and the non-DI path end here.</summary>
public class CacheComposer(IQuestionNormalizerFactory? normalizerFactory = null, IEmbedderResolver? embedderResolver = null) : ICacheComposer
{
    private readonly IQuestionNormalizerFactory? _normalizerFactory = normalizerFactory;
    private readonly IEmbedderResolver _embedderResolver = embedderResolver ?? new EmbedderResolver();

    /// <inheritdoc/>
    public virtual SemdisCache Compose(CacheBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        SemdisCacheOptions options = context.Options;
        IComponentRegistry registry = context.Registry;
        var component = new ComponentContext(context.Name, context.Services, context.TimeProvider, options) { Registry = registry };

        IEmbedder embedder = _embedderResolver.Resolve(context, component);

        var storeOptions = new InMemoryStoreOptions
        {
            SimilarityThreshold = options.SimilarityThreshold ?? throw new InvalidOperationException($"Cache '{context.Name}': SimilarityThreshold is required."),
            ExactMatch = options.ExactMatch,
            TimeToLive = options.TimeToLive,
            MaxEntries = options.Limits.MaxEntries,
            MaxBytes = options.Limits.MaxBytes,
            MaxEntryBytes = options.Limits.MaxEntryBytes,
            TimeProvider = context.TimeProvider,
        };

        var components = new InMemoryStoreComponents
        {
            Normalizer = registry.Normalizer?.Invoke(component) ?? _normalizerFactory?.Create(options.ExactMatch),
            VectorIndexFactory = registry.VectorIndex?.Invoke(component),
            EvictionPolicy = registry.EvictionPolicy?.Invoke(component),
            SizeEstimator = registry.SizeEstimator?.Invoke(component),
            MatchGuard = registry.MatchGuard?.Invoke(component),
        };

        return new SemdisCache(context.Name, new InMemoryStore(storeOptions, components), embedder);
    }
}
