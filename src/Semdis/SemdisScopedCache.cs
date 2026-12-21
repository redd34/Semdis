using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis;

/// <summary>A cache handle bound to one scope. Captures the scope version before any awaited work.</summary>
/// <param name="owner">The cache that created this handle.</param>
/// <param name="scope">The scope the handle is bound to.</param>
public class SemdisScopedCache(SemdisCache owner, CacheScope scope) : ISemdisScopedCache
{
    private readonly ISemdisStore _store = owner.Store;
    private readonly IEmbedder _embedder = owner.Embedder;

    /// <inheritdoc/>
    public long ScopeVersion => _store.GetScopeVersion(scope);

    /// <inheritdoc/>
    public ValueTask<CacheLookupResult> GetAsync(string question, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(question);
        cancellationToken.ThrowIfCancellationRequested();
        CacheLookupResult exact = _store.FindExact(scope, question);
        return exact.IsHit ? new ValueTask<CacheLookupResult>(exact) : GetSimilarAsync(question, cancellationToken);
    }

    /// <inheritdoc/>
    public async ValueTask<CacheEntry?> SetAsync(string question, CachedResponse response, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(question);
        ArgumentNullException.ThrowIfNull(response);
        options?.Validate(nameof(options)); // before the embedding, so invalid options cost nothing
        cancellationToken.ThrowIfCancellationRequested();
        long version = ScopeVersion;
        ReadOnlyMemory<float> vector = await _embedder.EmbedAsync(question, cancellationToken).ConfigureAwait(false);
        return TryStore(question, response, vector, options, version);
    }

    /// <inheritdoc/>
    public async ValueTask<CachedResponse> GetOrCreateAsync<TState>(
        string question,
        TState state,
        Func<TState, CancellationToken, ValueTask<CachedResponse>> factory,
        CacheEntryOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(question);
        ArgumentNullException.ThrowIfNull(factory);
        options?.Validate(nameof(options)); // before the embedding and the factory, so a paid answer is never lost to bad options
        cancellationToken.ThrowIfCancellationRequested();
        long version = ScopeVersion; // before any awaited work, so a late answer cannot resurrect invalidated data
        CacheLookupResult exact = _store.FindExact(scope, question);
        if (exact.IsHit)
        {
            return exact.Entry.Response;
        }

        ReadOnlyMemory<float> vector = await _embedder.EmbedAsync(question, cancellationToken).ConfigureAwait(false);
        CacheLookupResult similar = _store.FindSimilar(scope, vector.Span);
        if (similar.IsHit)
        {
            return similar.Entry.Response;
        }

        CachedResponse response = await factory(state, cancellationToken).ConfigureAwait(false);
        TryStore(question, response, vector, options, version); // reuses the vector: a miss embeds exactly once
        return response;
    }

    /// <inheritdoc/>
    public ValueTask<bool> RemoveAsync(Guid entryId, CancellationToken cancellationToken = default) => new(_store.Remove(scope, entryId));

    /// <inheritdoc/>
    public ValueTask<int> RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) => new(_store.RemoveByTag(scope, tag));

    /// <inheritdoc/>
    public ValueTask<int> InvalidateScopeAsync(CancellationToken cancellationToken = default) => new(_store.RemoveScope(scope));

    private async ValueTask<CacheLookupResult> GetSimilarAsync(string question, CancellationToken cancellationToken)
    {
        ReadOnlyMemory<float> vector = await _embedder.EmbedAsync(question, cancellationToken).ConfigureAwait(false);
        return _store.FindSimilar(scope, vector.Span);
    }

    private CacheEntry? TryStore(string question, CachedResponse response, ReadOnlyMemory<float> vector, CacheEntryOptions? options, long version)
    {
        var stored = new CacheEntryOptions
        {
            TimeToLive = options?.TimeToLive,
            Tags = options?.Tags,
            ExpectedScopeVersion = options?.ExpectedScopeVersion ?? version,
        };
        return _store.TryStore(scope, question, response, vector.Span, stored).Entry;
    }
}
