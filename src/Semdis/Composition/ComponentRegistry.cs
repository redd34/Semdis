using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Semdis;

/// <summary>Per-cache registrations: typed component factories, option configuration and the embedder source. Internal on purpose.</summary>
internal sealed class ComponentRegistry
{
    private readonly Dictionary<Type, List<Delegate>> _componentOptions = [];

    public List<Action<SemdisCacheOptions>> ConfigureActions { get; } = [];

    public Func<ComponentContext, IEmbedder>? Embedder { get; set; }

    public Func<IServiceProvider?, IEmbeddingGenerator<string, Embedding<float>>>? Generator { get; set; }

    public object? GeneratorKey { get; set; }

    public Func<ComponentContext, IQuestionNormalizer>? Normalizer { get; set; }

    public Func<ComponentContext, IVectorIndexFactory>? VectorIndex { get; set; }

    public Func<ComponentContext, IEvictionPolicy>? EvictionPolicy { get; set; }

    public Func<ComponentContext, ISizeEstimator>? SizeEstimator { get; set; }

    public Func<ComponentContext, IMatchGuard>? MatchGuard { get; set; }

    public void AddComponentOptions<TOptions>(Action<TOptions> configure)
        where TOptions : class, new()
    {
        if (!_componentOptions.TryGetValue(typeof(TOptions), out List<Delegate>? list))
        {
            _componentOptions[typeof(TOptions)] = list = [];
        }

        list.Add(configure);
    }

    public TOptions ResolveOptions<TOptions>(string cacheName, IServiceProvider? services)
        where TOptions : class, new()
    {
        if (services?.GetService<IOptionsMonitor<TOptions>>() is { } monitor)
        {
            return monitor.Get(cacheName); // DI path: validated by the options pipeline
        }

        var options = new TOptions();
        if (_componentOptions.TryGetValue(typeof(TOptions), out List<Delegate>? list))
        {
            foreach (Delegate configure in list)
            {
                ((Action<TOptions>)configure)(options);
            }
        }

        Validator.ValidateObject(options, new ValidationContext(options), validateAllProperties: true);
        return options;
    }
}
