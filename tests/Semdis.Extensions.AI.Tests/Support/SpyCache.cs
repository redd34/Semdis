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

    public int Count => inner.Count;

    public long EstimatedBytes => inner.EstimatedBytes;

    public CacheEntry Store(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
    {
        Interlocked.Increment(ref _store);
        return inner.Store(scope, question, response, embedding, options);
    }

    public StoreResult TryStore(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
    {
        Interlocked.Increment(ref _store);
        OnTryStore?.Invoke();
        return inner.TryStore(scope, question, response, embedding, options);
    }

    public CacheLookupResult FindExact(CacheScope scope, string question)
    {
        Interlocked.Increment(ref _exact);
        OnFindExact?.Invoke(scope);
        return inner.FindExact(scope, question);
    }

    public CacheLookupResult FindSimilar(CacheScope scope, ReadOnlySpan<float> embedding)
    {
        Interlocked.Increment(ref _similar);
        OnFindSimilar?.Invoke();
        CacheLookupResult result = inner.FindSimilar(scope, embedding);
        return MapSimilar is { } map ? map(result) : result;
    }

    public CacheLookupResult FindSimilar(CacheScope scope, ReadOnlySpan<float> embedding, float threshold)
    {
        Interlocked.Increment(ref _similar);
        OnFindSimilar?.Invoke();
        CacheLookupResult result = inner.FindSimilar(scope, embedding, threshold);
        return MapSimilar is { } map ? map(result) : result;
    }

    public long GetScopeVersion(CacheScope scope)
    {
        Interlocked.Increment(ref _version);
        return inner.GetScopeVersion(scope);
    }

    public bool Remove(Guid entryId)
    {
        Interlocked.Increment(ref _other);
        return inner.Remove(entryId);
    }

    public bool Remove(CacheScope scope, Guid entryId)
    {
        Interlocked.Increment(ref _other);
        return inner.Remove(scope, entryId);
    }

    public int RemoveScope(CacheScope scope)
    {
        Interlocked.Increment(ref _other);
        return inner.RemoveScope(scope);
    }

    public int RemoveByTag(CacheScope scope, string tag)
    {
        Interlocked.Increment(ref _other);
        return inner.RemoveByTag(scope, tag);
    }

    public int Compact()
    {
        Interlocked.Increment(ref _other);
        return inner.Compact();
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
