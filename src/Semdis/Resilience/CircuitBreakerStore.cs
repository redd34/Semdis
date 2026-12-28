using System.Globalization;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Constants;

namespace Semdis.Resilience;

/// <summary>
/// An <see cref="ISemdisStore"/> that stops the lookups and writes of another store for a while after they failed several times in a row.
/// Removals, compaction and statistics always reach the store and do not count.
/// </summary>
/// <remarks>
/// <c>AddCircuitBreaker()</c> creates one per cache. Without dependency injection, wrap your store by hand and pass the result to the
/// <see cref="SemdisCache"/> constructor.
/// </remarks>
public class CircuitBreakerStore : ISemdisStore
{
    private readonly CircuitBreaker _breaker;

    /// <summary>Initializes a new instance of the <see cref="CircuitBreakerStore"/> class.</summary>
    /// <param name="inner">The store that does the work.</param>
    /// <param name="cacheName">The cache name, for the error message.</param>
    /// <param name="options">When to stop calling, and for how long.</param>
    /// <param name="timeProvider">The clock. The system clock if none is given.</param>
    public CircuitBreakerStore(ISemdisStore inner, string cacheName, SemdisCircuitBreakerOptions options, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentException.ThrowIfNullOrEmpty(cacheName);
        Inner = inner;
        _breaker = new CircuitBreaker(options, timeProvider, string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.StoreCircuitOpen, cacheName));
    }

    /// <summary>Gets the store that does the work.</summary>
    public ISemdisStore Inner { get; }

    /// <inheritdoc/>
    public float SimilarityThreshold => Inner.SimilarityThreshold;

    /// <inheritdoc/>
    public ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default) => Inner.GetStatsAsync(cancellationToken);

    /// <inheritdoc/>
    /// <exception cref="CircuitOpenException">The store failed several times in a row and is not called for now.</exception>
    public ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default) =>
        _breaker.CallAsync(static (c, token) => c.Inner.StoreAsync(c.scope, c.question, c.response, c.embedding, c.options, token), (Inner, scope, question, response, embedding, options), cancellationToken);

    /// <inheritdoc/>
    /// <exception cref="CircuitOpenException">The store failed several times in a row and is not called for now.</exception>
    public ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default) =>
        _breaker.CallAsync(static (c, token) => c.Inner.TryStoreAsync(c.scope, c.question, c.response, c.embedding, c.options, token), (Inner, scope, question, response, embedding, options), cancellationToken);

    /// <inheritdoc/>
    /// <exception cref="CircuitOpenException">The store failed several times in a row and is not called for now.</exception>
    public ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default) =>
        _breaker.CallAsync(static (c, token) => c.Inner.FindExactAsync(c.scope, c.question, token), (Inner, scope, question), cancellationToken);

    /// <inheritdoc/>
    /// <exception cref="CircuitOpenException">The store failed several times in a row and is not called for now.</exception>
    public ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default) =>
        _breaker.CallAsync(static (c, token) => c.Inner.FindSimilarAsync(c.scope, c.embedding, c.threshold, token), (Inner, scope, embedding, threshold), cancellationToken);

    /// <inheritdoc/>
    /// <exception cref="CircuitOpenException">The store failed several times in a row and is not called for now.</exception>
    public ValueTask<IReadOnlyList<CacheLookupResult>> FindCandidatesAsync(CacheScope scope, ReadOnlyMemory<float> embedding, int count, float? threshold = null, CancellationToken cancellationToken = default) =>
        _breaker.CallAsync(static (c, token) => c.Inner.FindCandidatesAsync(c.scope, c.embedding, c.count, c.threshold, token), (Inner, scope, embedding, count, threshold), cancellationToken);

    /// <inheritdoc/>
    /// <exception cref="CircuitOpenException">The store failed several times in a row and is not called for now.</exception>
    public ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default) =>
        _breaker.CallAsync(static (c, token) => c.Inner.GetScopeVersionAsync(c.scope, token), (Inner, scope), cancellationToken);

    /// <inheritdoc/>
    public ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default) => Inner.RemoveAsync(scope, entryId, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default) => Inner.RemoveScopeAsync(scope, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<int> RemoveTenantAsync(string tenantId, CancellationToken cancellationToken = default) => Inner.RemoveTenantAsync(tenantId, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default) => Inner.RemoveByTagAsync(scope, tag, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<int> CompactAsync(CancellationToken cancellationToken = default) => Inner.CompactAsync(cancellationToken);
}
