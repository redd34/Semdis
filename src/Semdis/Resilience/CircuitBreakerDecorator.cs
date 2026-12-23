using Microsoft.Extensions.Options;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Composition;
using Semdis.Interfaces;

namespace Semdis.Resilience;

/// <summary>Puts a circuit breaker in front of every store and another in front of every embedder. Registered by <c>AddCircuitBreaker()</c>.</summary>
/// <param name="options">When to stop calling, and for how long.</param>
public class CircuitBreakerDecorator(IOptions<SemdisCircuitBreakerOptions> options) : ISemdisStoreDecorator, IEmbedderDecorator
{
    /// <inheritdoc/>
    public virtual ISemdisStore Decorate(StoreCreationContext context, StoreCapabilities capabilities, ISemdisStore store)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new CircuitBreakerStore(store, context.CacheName, options.Value, context.TimeProvider);
    }

    /// <inheritdoc/>
    public virtual IEmbedder Decorate(ComponentContext context, IEmbedder embedder)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new CircuitBreakerEmbedder(embedder, context.CacheName, options.Value, context.TimeProvider);
    }
}
