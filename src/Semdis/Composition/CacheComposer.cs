using Semdis.InMemory;

namespace Semdis;

/// <summary>The single composition root: both the DI and the non-DI path end here.</summary>
internal static class CacheComposer
{
    public static SemdisCache Compose(CacheBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        SemdisCacheOptions options = context.Options;
        ComponentRegistry registry = context.Registry;
        var component = new ComponentContext(context.Name, context.Services, context.TimeProvider, options) { Registry = registry };

        IEmbedder embedder = EmbedderResolver.Resolve(context, component);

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
            Normalizer = registry.Normalizer?.Invoke(component),
            VectorIndexFactory = registry.VectorIndex?.Invoke(component),
            EvictionPolicy = registry.EvictionPolicy?.Invoke(component),
            SizeEstimator = registry.SizeEstimator?.Invoke(component),
            MatchGuard = registry.MatchGuard?.Invoke(component),
        };

        return new SemdisCache(context.Name, new InMemoryStore(storeOptions, components), embedder);
    }
}
