using System.Collections.Concurrent;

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

    public bool KeepsSources => _inner is ISemdisCacheEngine { KeepsSources: true };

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

/// <summary>The store calls a test can hold up or break through <see cref="SpyStore.Gate"/>.</summary>
internal enum StoreCall
{
    Version,
    Exact,
    Similar,
    TryStore,
}

internal sealed class SpyStore(ISemdisStore inner) : ISemdisStore
{
    private readonly CancellationToken[] _tokens = new CancellationToken[4];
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

    /// <summary>Gets what each lookup of several candidates asked for.</summary>
    public ConcurrentQueue<(int Count, float? Threshold)> CandidateCalls { get; } = [];

    public Action? OnTryStore { get; set; }

    /// <summary>
    /// Gets or sets a step that runs when a call reaches the store, before the real store, with the token the call received. Throw from it to fail
    /// synchronously, return a faulted task to fail asynchronously, or return a task that yields, never ends, or waits for the token, to play a database.
    /// </summary>
    public Func<StoreCall, CancellationToken, ValueTask>? Gate { get; set; }

    public int ExactCalls => Volatile.Read(ref _exact);

    public int SimilarCalls => Volatile.Read(ref _similar);

    public int StoreCalls => Volatile.Read(ref _store);

    public int TotalCalls => ExactCalls + SimilarCalls + StoreCalls + Volatile.Read(ref _version) + Volatile.Read(ref _other);

    public float SimilarityThreshold => inner.SimilarityThreshold;

    /// <summary>Gets the token the last call of a kind received.</summary>
    public CancellationToken TokenOf(StoreCall call) => _tokens[(int)call];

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
        return Through(StoreCall.TryStore, () => inner.TryStoreAsync(scope, question, response, embedding, options, cancellationToken), cancellationToken);
    }

    public ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _exact);
        OnFindExact?.Invoke(scope);
        return Through(StoreCall.Exact, () => inner.FindExactAsync(scope, question, cancellationToken), cancellationToken);
    }

    public ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _similar);
        return Through(StoreCall.Similar, () => SimilarAsync(scope, embedding, threshold, cancellationToken), cancellationToken);
    }

    public ValueTask<IReadOnlyList<CacheLookupResult>> FindCandidatesAsync(CacheScope scope, ReadOnlyMemory<float> embedding, int count, float? threshold = null, CancellationToken cancellationToken = default)
    {
        CandidateCalls.Enqueue((count, threshold));
        return Through(StoreCall.Similar, () => inner.FindCandidatesAsync(scope, embedding, count, threshold, cancellationToken), cancellationToken);
    }

    public ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _version);
        return Through(StoreCall.Version, () => inner.GetScopeVersionAsync(scope, cancellationToken), cancellationToken);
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

    // OnFindSimilar runs inside the async method, so what it throws is a faulted task, as it always was.
    private async ValueTask<CacheLookupResult> SimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold, CancellationToken cancellationToken)
    {
        OnFindSimilar?.Invoke();
        CacheLookupResult result = await inner.FindSimilarAsync(scope, embedding, threshold, cancellationToken);
        return MapSimilar is { } map ? map(result) : result;
    }

    // Without a gate, or with one that completed at once, the call stays synchronous like the in-memory store; otherwise it goes on after the gate.
    private ValueTask<T> Through<T>(StoreCall call, Func<ValueTask<T>> next, CancellationToken cancellationToken)
    {
        _tokens[(int)call] = cancellationToken;
        if (Gate is not { } gate)
        {
            return next();
        }

        ValueTask step = gate(call, cancellationToken);
        return step.IsCompletedSuccessfully ? next() : AfterAsync(step, next);
    }

    private static async ValueTask<T> AfterAsync<T>(ValueTask step, Func<ValueTask<T>> next)
    {
        await step.ConfigureAwait(false);
        return await next().ConfigureAwait(false);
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
