using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Semdis;

internal sealed class SemdisCacheBuilder(string name, IServiceCollection services, SemdisRegistrations? registrations) : ISemdisCacheBuilder
{
    public ComponentRegistry Registry { get; } = new();

    public string Name { get; } = name;

    public IServiceCollection Services { get; } = services;

    public ISemdisCacheBuilder Configure(Action<SemdisCacheOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        Registry.ConfigureActions.Add(configure);
        return this;
    }

    public ISemdisCacheBuilder UseEmbeddingGenerator(IEmbeddingGenerator<string, Embedding<float>> instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        Registry.Generator = _ => instance;
        return this;
    }

    public ISemdisCacheBuilder UseEmbeddingGenerator(Func<IServiceProvider, IEmbeddingGenerator<string, Embedding<float>>> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        Registry.Generator = sp => factory(sp ?? throw new InvalidOperationException($"Cache '{Name}': a generator factory needs a service provider."));
        return this;
    }

    public ISemdisCacheBuilder UseEmbeddingGeneratorKey(object serviceKey)
    {
        ArgumentNullException.ThrowIfNull(serviceKey);
        Registry.GeneratorKey = serviceKey;
        return this;
    }

    public ISemdisCacheBuilder UseEmbedder(Func<ComponentContext, IEmbedder> factory)
    {
        Registry.Embedder = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    public ISemdisCacheBuilder UseNormalizer(Func<ComponentContext, IQuestionNormalizer> factory)
    {
        Registry.Normalizer = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    public ISemdisCacheBuilder UseVectorIndex(Func<ComponentContext, IVectorIndexFactory> factory)
    {
        Registry.VectorIndex = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    public ISemdisCacheBuilder UseEvictionPolicy(Func<ComponentContext, IEvictionPolicy> factory)
    {
        Registry.EvictionPolicy = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    public ISemdisCacheBuilder UseSizeEstimator(Func<ComponentContext, ISizeEstimator> factory)
    {
        Registry.SizeEstimator = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    public ISemdisCacheBuilder UseMatchGuard(Func<ComponentContext, IMatchGuard> factory)
    {
        Registry.MatchGuard = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    public ISemdisCacheBuilder ConfigureComponent<TOptions>(string sectionName, Action<TOptions>? configure = null)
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
}
