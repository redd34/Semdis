using Microsoft.Extensions.DependencyInjection.Extensions;
using Semdis;
using Semdis.Abstractions.Interfaces;
using Semdis.Interfaces;
using Semdis.Resilience;

#pragma warning disable IDE0130 // Namespace does not match folder structure: standard .NET discoverability convention for AddX/UseX extensions
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>Turns the circuit breakers on.</summary>
public static class SemdisCircuitBreakerBuilderExtensions
{
    /// <summary>
    /// Stops calling the store or the embedder of a cache for a while after it failed several times in a row, for every cache of this
    /// container. A call in that time fails at once with <see cref="CircuitOpenException"/>, so an outage does not cost each request a
    /// timeout. Calling it again only applies <paramref name="configure"/> as well.
    /// </summary>
    /// <remarks>
    /// Each cache has one circuit breaker for its store and one for its embedder. The cache's <see cref="SemdisCache.Store"/> is then a
    /// <see cref="CircuitBreakerStore"/>, and its <see cref="SemdisCache.Embedder"/> a <see cref="CircuitBreakerEmbedder"/>, unless another decorator wraps them.
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="configure">Changes the number of failures or the length of the break.</param>
    /// <returns>The same builder.</returns>
    public static ISemdisBuilder AddCircuitBreaker(this ISemdisBuilder builder, Action<SemdisCircuitBreakerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddOptions<SemdisCircuitBreakerOptions>().ValidateDataAnnotations().ValidateOnStart();
        if (configure is not null)
        {
            builder.Services.Configure(configure);
        }

        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<ISemdisStoreDecorator, CircuitBreakerDecorator>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IEmbedderDecorator, CircuitBreakerDecorator>());
        return builder;
    }
}
