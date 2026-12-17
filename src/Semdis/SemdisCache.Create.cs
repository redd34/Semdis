using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Semdis.Abstractions.Interfaces;
using Semdis.Composition;
using Semdis.Constants;
using Semdis.DependencyInjection;
using Semdis.Interfaces;

namespace Semdis;

public partial class SemdisCache
{
    /// <summary>Creates a cache without dependency injection.</summary>
    /// <remarks>The caller keeps ownership of <paramref name="generator"/>: Semdis never disposes it, so dispose it after the cache is no longer used.</remarks>
    /// <param name="generator">The embedding generator; its metadata supplies the model id and dimensions.</param>
    /// <param name="threshold">The minimum cosine similarity, above 0 and at most 1.</param>
    /// <returns>The cache.</returns>
    public static ISemdisCache Create(IEmbeddingGenerator<string, Embedding<float>> generator, float threshold) =>
        Create(SemdisConstants.Defaults.CacheName, b => b.Configure(o => o.SimilarityThreshold = threshold).UseEmbeddingGenerator(generator));

    /// <summary>Creates a named cache without dependency injection, through the same composition code as <c>AddSemdis</c>.</summary>
    /// <param name="name">The cache name.</param>
    /// <param name="configure">The configuration.</param>
    /// <returns>The cache.</returns>
    public static ISemdisCache Create(string name, Action<ISemdisCacheBuilder> configure)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new SemdisCacheBuilder(name, new ServiceCollection(), registrations: null);
        configure(builder);

        var options = new SemdisCacheOptions();
        foreach (Action<SemdisCacheOptions> action in builder.Registry.ConfigureActions)
        {
            action(options);
        }

        ValidateOptionsResult result = new SemdisCacheOptionsValidator().Validate(name, options);
        if (result.Failed)
        {
            throw new OptionsValidationException(name, typeof(SemdisCacheOptions), result.Failures);
        }

        return new CacheComposer().Compose(new CacheBuildContext(name, options, builder.Registry, Services: null, TimeProvider.System));
    }
}
