using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Semdis.Abstractions.Interfaces;
using Semdis.Composition;

namespace Semdis.Interfaces;

/// <summary>Configures one named cache: options, embedder and replacement components.</summary>
public interface ISemdisCacheBuilder
{
    /// <summary>Gets the cache name.</summary>
    string Name { get; }

    /// <summary>Gets the service collection. When built without dependency injection it is a private, unused collection.</summary>
    IServiceCollection Services { get; }

    /// <summary>Configures the cache options; runs after the defaults and the configuration file.</summary>
    /// <param name="configure">The configuration.</param>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder Configure(Action<SemdisCacheOptions> configure);

    /// <summary>Uses a specific generator instance. Semdis never disposes a generator: the caller (or the container that owns it) keeps ownership and must outlive the cache.</summary>
    /// <param name="instance">The generator.</param>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder UseEmbeddingGenerator(IEmbeddingGenerator<string, Embedding<float>> instance);

    /// <summary>
    /// Uses a generator created from the container. The factory runs once, when the cache is first resolved, and Semdis does not dispose the result.
    /// To have the container dispose a disposable generator, register it as a service and use <see cref="UseEmbeddingGeneratorKey"/> or resolve it with <c>GetRequiredService</c> inside the factory.
    /// </summary>
    /// <param name="factory">The factory.</param>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder UseEmbeddingGenerator(Func<IServiceProvider, IEmbeddingGenerator<string, Embedding<float>>> factory);

    /// <summary>Uses the keyed generator registered under <paramref name="serviceKey"/>.</summary>
    /// <param name="serviceKey">The key.</param>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder UseEmbeddingGeneratorKey(object serviceKey);

    /// <summary>Bypasses Microsoft.Extensions.AI with a custom embedder.</summary>
    /// <param name="factory">The factory.</param>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder UseEmbedder(Func<ComponentContext, IEmbedder> factory);

    /// <summary>Replaces the question normalizer.</summary>
    /// <param name="factory">The factory.</param>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder UseNormalizer(Func<ComponentContext, IQuestionNormalizer> factory);

    /// <summary>Replaces the vector index.</summary>
    /// <param name="factory">The factory.</param>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder UseVectorIndex(Func<ComponentContext, IVectorIndexFactory> factory);

    /// <summary>Replaces the eviction policy. A factory, because policies are stateful per store.</summary>
    /// <param name="factory">The factory.</param>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder UseEvictionPolicy(Func<ComponentContext, IEvictionPolicy> factory);

    /// <summary>Replaces the size estimator.</summary>
    /// <param name="factory">The factory.</param>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder UseSizeEstimator(Func<ComponentContext, ISizeEstimator> factory);

    /// <summary>Installs a match guard.</summary>
    /// <param name="factory">The factory.</param>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder UseMatchGuard(Func<ComponentContext, IMatchGuard> factory);

    /// <summary>
    /// Uses a policy that decides whether an answer may be cached with its sources. It runs only when the cache saves sources (<see cref="SemdisCacheOptions.Sources"/>),
    /// with every store. One instance serves the whole cache, so it must not keep anything of one request or user.
    /// </summary>
    /// <param name="factory">Creates the policy, once. It must not return <see langword="null"/>.</param>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder UseSourcePolicy(Func<ComponentContext, ISourcePolicy> factory);

    /// <summary>Uses a specific store factory for this cache. Different caches can use different factories.</summary>
    /// <param name="factory">The store factory.</param>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder UseStore(ISemdisStoreFactory factory);

    /// <summary>Uses a store factory created while the cache is built.</summary>
    /// <param name="factory">The factory of the store factory. It must not return <see langword="null"/>; composing the cache throws if it does.</param>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder UseStore(Func<ComponentContext, ISemdisStoreFactory> factory);

    /// <summary>
    /// Uses the store factory <typeparamref name="TFactory"/>. With dependency injection it is registered as a singleton (unless already registered) and resolved from the container;
    /// without it, the type needs a public parameterless constructor.
    /// The factory is one shared instance for every cache that selects it, so it must be thread-safe and key any state by <c>StoreCreationContext.CacheName</c>.
    /// </summary>
    /// <typeparam name="TFactory">The store factory type.</typeparam>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder UseStore<TFactory>()
        where TFactory : class, ISemdisStoreFactory;

    /// <summary>Uses the in-memory store for this cache, even when the container's default store was replaced.</summary>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder UseInMemory();

    /// <summary>Adds settings for a component without changing core options.</summary>
    /// <typeparam name="TOptions">The component's options type.</typeparam>
    /// <param name="sectionName">The section under <c>Semdis:Caches:{name}:Components</c>.</param>
    /// <param name="configure">Optional code configuration.</param>
    /// <returns>This builder.</returns>
    ISemdisCacheBuilder ConfigureComponent<TOptions>(string sectionName, Action<TOptions>? configure = null)
        where TOptions : class, new();
}
