namespace Semdis.Extensions.AI.Tests.Support;

/// <summary>Wraps a real cache and counts every engine and embedder call. Exposes the stages like <c>SemdisCache</c> does.</summary>
internal sealed class SpyCache : ISemdisCache, ISemdisCacheEngine
{
    private readonly ISemdisCache _inner;

    public SpyCache(ISemdisCache inner, SpyStore store, SpyEmbedder embedder)
    {
        _inner = inner;
        Store = store;
        Embedder = embedder;
    }

    public string Name => _inner.Name;

    public ISemdisStore Store { get; }

    public IEmbedder Embedder { get; }

    public SpyStore Spy => (SpyStore)Store;

    public SpyEmbedder SpyEmbedder => (SpyEmbedder)Embedder;

    public ISemdisScopedCache ForScope(SemdisScope scope) => _inner.ForScope(scope);

    public ValueTask<int> CompactAsync(CancellationToken cancellationToken = default) => _inner.CompactAsync(cancellationToken);
}

/// <summary>A cache that hides its stages: forces the degraded path.</summary>
internal sealed class OpaqueCache(ISemdisCache inner) : ISemdisCache
{
    public string Name => inner.Name;

    public ISemdisScopedCache ForScope(SemdisScope scope) => inner.ForScope(scope);

    public ValueTask<int> CompactAsync(CancellationToken cancellationToken = default) => inner.CompactAsync(cancellationToken);
}

internal sealed class SpyStore(ISemdisStore inner) : ISemdisStore
{
    private int _exact;
    private int _similar;
    private int _store;
    private int _version;
    private int _other;

    public ISemdisStore Inner => inner;

    public Action<CacheScope>? OnFindExact { get; set; }

    public Action? OnFindSimilar { get; set; }

    /// <summary>Gets or sets a rewrite of every semantic lookup result, to play a store that returns odd similarities.</summary>
    public Func<CacheLookupResult, CacheLookupResult>? MapSimilar { get; set; }

    public Action? OnTryStore { get; set; }

    public Func<StoreResult?>? TryStoreOverride { get; set; }

    public int ExactCalls => Volatile.Read(ref _exact);

    public int SimilarCalls => Volatile.Read(ref _similar);

    public int StoreCalls => Volatile.Read(ref _store);

    public int TotalCalls => ExactCalls + SimilarCalls + StoreCalls + Volatile.Read(ref _version) + Volatile.Read(ref _other);

    public float SimilarityThreshold => inner.SimilarityThreshold;

    public ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default) => inner.GetStatsAsync(cancellationToken);

    public ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _store);
        return inner.StoreAsync(scope, question, response, embedding, options, cancellationToken);
    }

    public ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _store);
        OnTryStore?.Invoke();
        return inner.TryStoreAsync(scope, question, response, embedding, options, cancellationToken);
    }

    public ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _exact);
        OnFindExact?.Invoke(scope);
        return inner.FindExactAsync(scope, question, cancellationToken);
    }

    public async ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _similar);
        OnFindSimilar?.Invoke();
        CacheLookupResult result = await inner.FindSimilarAsync(scope, embedding, threshold, cancellationToken);
        return MapSimilar is { } map ? map(result) : result;
    }

    public ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _version);
        return inner.GetScopeVersionAsync(scope, cancellationToken);
    }

    public ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _other);
        return inner.RemoveAsync(scope, entryId, cancellationToken);
    }

    public ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _other);
        return inner.RemoveScopeAsync(scope, cancellationToken);
    }

    public ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _other);
        return inner.RemoveByTagAsync(scope, tag, cancellationToken);
    }

    public ValueTask<int> CompactAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _other);
        return inner.CompactAsync(cancellationToken);
    }
}

internal sealed class SpyEmbedder(IEmbedder inner) : IEmbedder
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public Func<string, CancellationToken, ValueTask>? Before { get; set; }

    public Exception? Throw { get; set; }

    public int? WrongDimensions { get; set; }

    public float[]? FixedVector { get; set; }

    public EmbedderIdentity Identity => inner.Identity;

    public async ValueTask<ReadOnlyMemory<float>> EmbedAsync(string text, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        if (Before is { } before)
        {
            await before(text, cancellationToken).ConfigureAwait(false);
        }

        if (Throw is { } ex)
        {
            throw ex;
        }

        ReadOnlyMemory<float> vector = FixedVector ?? await inner.EmbedAsync(text, cancellationToken).ConfigureAwait(false);
        return WrongDimensions is { } d ? new float[d] : vector;
    }
}
