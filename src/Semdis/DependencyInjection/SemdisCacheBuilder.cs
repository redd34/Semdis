using System.Globalization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Semdis.Abstractions.Interfaces;
using Semdis.Composition;
using Semdis.Constants;
using Semdis.Interfaces;
using Semdis.Stores;

namespace Semdis.DependencyInjection;

/// <summary>The default <see cref="ISemdisCacheBuilder"/>: collects the configuration of one named cache.</summary>
/// <param name="name">The cache name.</param>
/// <param name="services">The service collection.</param>
/// <param name="registrations">The shared registration state, or <see langword="null"/> when built without dependency injection.</param>
public class SemdisCacheBuilder(string name, IServiceCollection services, ISemdisRegistrations? registrations) : ISemdisCacheBuilder, IRegisteredCacheBuilder
{
    /// <inheritdoc/>
    public IComponentRegistry Registry { get; } = new ComponentRegistry();

    /// <summary>Gets the name of the cache being built.</summary>
    public string Name { get; } = name;

    /// <inheritdoc/>
    public IServiceCollection Services { get; } = services;

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder Configure(Action<SemdisCacheOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        Registry.ConfigureActions.Add(configure);
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder UseEmbeddingGenerator(IEmbeddingGenerator<string, Embedding<float>> instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        Registry.Generator = _ => instance;
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder UseEmbeddingGenerator(Func<IServiceProvider, IEmbeddingGenerator<string, Embedding<float>>> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        Registry.Generator = sp => factory(sp ?? throw new InvalidOperationException($"Cache '{Name}': a generator factory needs a service provider."));
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder UseEmbeddingGeneratorKey(object serviceKey)
    {
        ArgumentNullException.ThrowIfNull(serviceKey);
        Registry.GeneratorKey = serviceKey;
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder UseEmbedder(Func<ComponentContext, IEmbedder> factory)
    {
        Registry.Embedder = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder UseNormalizer(Func<ComponentContext, IQuestionNormalizer> factory)
    {
        Registry.Normalizer = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder UseVectorIndex(Func<ComponentContext, IVectorIndexFactory> factory)
    {
        Registry.VectorIndex = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder UseEvictionPolicy(Func<ComponentContext, IEvictionPolicy> factory)
    {
        Registry.EvictionPolicy = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder UseSizeEstimator(Func<ComponentContext, ISizeEstimator> factory)
    {
        Registry.SizeEstimator = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder UseMatchGuard(Func<ComponentContext, IMatchGuard> factory)
    {
        Registry.MatchGuard = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder UseSourcePolicy(Func<ComponentContext, ISourcePolicy> factory)
    {
        Registry.SourcePolicy = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder UseStore(ISemdisStoreFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        Registry.StoreFactory = _ => factory;
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder UseStore(Func<ComponentContext, ISemdisStoreFactory> factory)
    {
        Registry.StoreFactory = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder UseStore<TFactory>()
        where TFactory : class, ISemdisStoreFactory
    {
        Services.TryAddSingleton<TFactory>();
        Registry.StoreFactory = context => context.Services?.GetService<TFactory>() ?? CreateWithoutContainer<TFactory>(context.CacheName);
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder UseInMemory()
    {
        Registry.StoreFactory = context => new InMemoryStoreFactory(context.Services?.GetService<IQuestionNormalizerFactory>());
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisCacheBuilder ConfigureComponent<TOptions>(string sectionName, Action<TOptions>? configure = null)
        where TOptions : class, new()
    {
        ArgumentException.ThrowIfNullOrEmpty(sectionName);
        if (configure is not null)
        {
            Registry.AddComponentOptions(configure);
        }

        if (registrations is not null)
        {
            // DI path: named options per cache, bound from configuration, validated with DataAnnotations at startup.
            OptionsBuilder<TOptions> builder = Services.AddOptions<TOptions>(Name).ValidateDataAnnotations().ValidateOnStart();
            builder.Configure(o => registrations.BindComponentSection(Name, sectionName, o));
            if (configure is not null)
            {
                builder.Configure(configure);
            }
        }

        return this;
    }

    private static TFactory CreateWithoutContainer<TFactory>(string cacheName)
        where TFactory : class, ISemdisStoreFactory
    {
        try
        {
            return Activator.CreateInstance<TFactory>();
        }
        catch (MissingMethodException ex)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.StoreFactoryNotCreatable, cacheName, typeof(TFactory).Name), ex);
        }
    }
}
