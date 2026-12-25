using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Semdis.Abstractions.Interfaces;
using Semdis.Interfaces;

namespace Semdis.Composition;

/// <summary>Per-cache registrations: typed component factories, option configuration and the embedder source.</summary>
public class ComponentRegistry : IComponentRegistry
{
    private readonly Dictionary<Type, List<Delegate>> _componentOptions = [];

    /// <inheritdoc/>
    public IList<Action<SemdisCacheOptions>> ConfigureActions { get; } = [];

    /// <inheritdoc/>
    public Func<ComponentContext, IEmbedder>? Embedder { get; set; }

    /// <inheritdoc/>
    public Func<IServiceProvider?, IEmbeddingGenerator<string, Embedding<float>>>? Generator { get; set; }

    /// <inheritdoc/>
    public object? GeneratorKey { get; set; }

    /// <inheritdoc/>
    public Func<ComponentContext, IQuestionNormalizer>? Normalizer { get; set; }

    /// <inheritdoc/>
    public Func<ComponentContext, IVectorIndexFactory>? VectorIndex { get; set; }

    /// <inheritdoc/>
    public Func<ComponentContext, IEvictionPolicy>? EvictionPolicy { get; set; }

    /// <inheritdoc/>
    public Func<ComponentContext, ISizeEstimator>? SizeEstimator { get; set; }

    /// <inheritdoc/>
    public Func<ComponentContext, IMatchGuard>? MatchGuard { get; set; }

    /// <inheritdoc/>
    public Func<ComponentContext, ISourcePolicy>? SourcePolicy { get; set; }

    /// <inheritdoc/>
    public Func<ComponentContext, ISemdisStoreFactory>? StoreFactory { get; set; }

    /// <inheritdoc/>
    public void AddComponentOptions<TOptions>(Action<TOptions> configure)
        where TOptions : class, new()
    {
        if (!_componentOptions.TryGetValue(typeof(TOptions), out List<Delegate>? list))
        {
            _componentOptions[typeof(TOptions)] = list = [];
        }

        list.Add(configure);
    }

    /// <inheritdoc/>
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
