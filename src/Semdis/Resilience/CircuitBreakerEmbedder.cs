using System.Globalization;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Constants;

namespace Semdis.Resilience;

/// <summary>An <see cref="IEmbedder"/> that stops calling another embedder for a while after it failed several times in a row.</summary>
/// <remarks><c>AddCircuitBreaker()</c> creates one per cache. Without dependency injection, wrap your embedder by hand.</remarks>
public class CircuitBreakerEmbedder : IEmbedder
{
    private readonly CircuitBreaker _breaker;

    /// <summary>Initializes a new instance of the <see cref="CircuitBreakerEmbedder"/> class.</summary>
    /// <param name="inner">The embedder that does the work.</param>
    /// <param name="cacheName">The cache name, for the error message.</param>
    /// <param name="options">When to stop calling, and for how long.</param>
    /// <param name="timeProvider">The clock. The system clock if none is given.</param>
    public CircuitBreakerEmbedder(IEmbedder inner, string cacheName, SemdisCircuitBreakerOptions options, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentException.ThrowIfNullOrEmpty(cacheName);
        Inner = inner;
        _breaker = new CircuitBreaker(options, timeProvider, string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.EmbedderCircuitOpen, cacheName));
    }

    /// <summary>Gets the embedder that does the work.</summary>
    public IEmbedder Inner { get; }

    /// <inheritdoc/>
    public EmbedderIdentity Identity => Inner.Identity;

    /// <inheritdoc/>
    /// <exception cref="CircuitOpenException">The embedder failed several times in a row and is not called for now.</exception>
    public ValueTask<ReadOnlyMemory<float>> EmbedAsync(string text, CancellationToken cancellationToken = default) =>
        _breaker.CallAsync(static (call, token) => call.Inner.EmbedAsync(call.text, token), (Inner, text), cancellationToken);

    /// <inheritdoc/>
    /// <remarks>The whole batch counts as one call.</remarks>
    /// <exception cref="CircuitOpenException">The embedder failed several times in a row and is not called for now.</exception>
    public ValueTask<IReadOnlyList<ReadOnlyMemory<float>>> EmbedManyAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
        _breaker.CallAsync(static (call, token) => call.Inner.EmbedManyAsync(call.texts, token), (Inner, texts), cancellationToken);
}
