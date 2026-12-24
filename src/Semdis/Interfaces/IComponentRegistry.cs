using Microsoft.Extensions.AI;
using Semdis.Abstractions.Interfaces;
using Semdis.Composition;

namespace Semdis.Interfaces;

/// <summary>Per-cache registrations: typed component factories, option configuration and the embedder source.</summary>
public interface IComponentRegistry
{
    /// <summary>Gets the actions that configure the cache options.</summary>
    IList<Action<SemdisCacheOptions>> ConfigureActions { get; }

    /// <summary>Gets or sets the factory of a custom embedder.</summary>
    Func<ComponentContext, IEmbedder>? Embedder { get; set; }

    /// <summary>Gets or sets the factory of the embedding generator.</summary>
    Func<IServiceProvider?, IEmbeddingGenerator<string, Embedding<float>>>? Generator { get; set; }

    /// <summary>Gets or sets the service key of the embedding generator.</summary>
    object? GeneratorKey { get; set; }

    /// <summary>Gets or sets the factory of the question normalizer.</summary>
    Func<ComponentContext, IQuestionNormalizer>? Normalizer { get; set; }

    /// <summary>Gets or sets the factory of the vector index.</summary>
    Func<ComponentContext, IVectorIndexFactory>? VectorIndex { get; set; }

    /// <summary>Gets or sets the factory of the eviction policy.</summary>
    Func<ComponentContext, IEvictionPolicy>? EvictionPolicy { get; set; }

    /// <summary>Gets or sets the factory of the size estimator.</summary>
    Func<ComponentContext, ISizeEstimator>? SizeEstimator { get; set; }

    /// <summary>Gets or sets the factory of the match guard.</summary>
    Func<ComponentContext, IMatchGuard>? MatchGuard { get; set; }

    /// <summary>Gets or sets the factory of the source policy. A set factory must not return <see langword="null"/>.</summary>
    Func<ComponentContext, ISourcePolicy>? SourcePolicy { get; set; }

    /// <summary>Gets or sets the factory of the store factory. <see langword="null"/> means the default store of the container, which is the in-memory store. A set factory must not return <see langword="null"/>.</summary>
    Func<ComponentContext, ISemdisStoreFactory>? StoreFactory { get; set; }

    /// <summary>Adds code configuration for a component's options.</summary>
    /// <typeparam name="TOptions">The component options type.</typeparam>
    /// <param name="configure">The configuration.</param>
    void AddComponentOptions<TOptions>(Action<TOptions> configure)
        where TOptions : class, new();

    /// <summary>Resolves the validated options of a component.</summary>
    /// <typeparam name="TOptions">The component options type.</typeparam>
    /// <param name="cacheName">The cache name.</param>
    /// <param name="services">The container, or <see langword="null"/> when built without dependency injection.</param>
    /// <returns>The options.</returns>
    TOptions ResolveOptions<TOptions>(string cacheName, IServiceProvider? services)
        where TOptions : class, new();
}
