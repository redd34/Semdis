namespace Semdis;

/// <summary>A cache handle bound to one scope. Captures the scope version before any awaited work.</summary>
internal sealed class SemdisScopedCache(SemdisCache owner, CacheScope scope) : ISemdisScopedCache
{
    private readonly ISemdisStore _store = owner.Store;
    private readonly IEmbedder _embedder = owner.Embedder;

    public long ScopeVersion => _store.GetScopeVersion(scope);

    public ValueTask<CacheLookupResult> GetAsync(string question, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(question);
        cancellationToken.ThrowIfCancellationRequested();
        CacheLookupResult exact = _store.FindExact(scope, question);
        return exact.IsHit ? new ValueTask<CacheLookupResult>(exact) : GetSimilarAsync(question, cancellationToken);
    }

    public async ValueTask<CacheEntry?> SetAsync(string question, CachedResponse response, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(question);
        ArgumentNullException.ThrowIfNull(response);
        cancellationToken.ThrowIfCancellationRequested();
        long version = ScopeVersion;
        ReadOnlyMemory<float> vector = await _embedder.EmbedAsync(question, cancellationToken).ConfigureAwait(false);
        return TryStore(question, response, vector, options, version);
    }

    public async ValueTask<CachedResponse> GetOrCreateAsync<TState>(
        string question,
        TState state,
        Func<TState, CancellationToken, ValueTask<CachedResponse>> factory,
        CacheEntryOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(question);
        ArgumentNullException.ThrowIfNull(factory);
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

    public ValueTask<bool> RemoveAsync(Guid entryId, CancellationToken cancellationToken = default) => new(_store.Remove(entryId));

    public ValueTask<int> RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) => new(_store.RemoveByTag(scope, tag));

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
