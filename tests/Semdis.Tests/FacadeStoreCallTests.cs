using Semdis.InMemory;

namespace Semdis.Tests;

/// <summary>
/// How the scope handle calls the store: an answer the factory already produced is never lost to cancellation or a store fault,
/// a store fault in <c>SetAsync</c> still surfaces, and a supplied scope version is not read again.
/// </summary>
public sealed class FacadeStoreCallTests
{
    private const string Question = "how do I return an item";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (SemdisCache Cache, CountingStore Store) NewCache()
    {
        var store = new CountingStore(new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f }));
        return (new SemdisCache("faq", store, new CoverageCallbackEmbedder()), store);
    }

    [Fact]
    public async Task GetOrCreateAsync_Returns_And_Stores_The_Answer_When_The_Caller_Cancels_During_A_Factory_That_Ignores_It()
    {
        (SemdisCache cache, _) = NewCache();
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        CachedResponse response = await handle.GetOrCreateAsync(Question, cts, static async (source, _) =>
        {
            await source.CancelAsync();
            return new CachedResponse("paid for");
        }, cancellationToken: cts.Token);

        Assert.Equal("paid for", response.Text);
        Assert.True((await handle.GetAsync(Question, Ct)).IsHit);
    }

    [Fact]
    public async Task GetOrCreateAsync_Returns_The_Answer_When_The_Store_Fails_After_The_Factory()
    {
        (SemdisCache cache, CountingStore store) = NewCache();
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);
        store.TryStoreFault = new InvalidOperationException("connection dropped");

        CachedResponse response = await handle.GetOrCreateAsync(Question, 0, static (_, _) => new ValueTask<CachedResponse>(new CachedResponse("paid for")), cancellationToken: Ct);

        Assert.Equal("paid for", response.Text);
        Assert.Equal(1, store.Count("TryStore"));
    }

    [Fact]
    public async Task GetOrCreateAsync_Does_Not_Swallow_A_Fatal_Store_Fault()
    {
        (SemdisCache cache, CountingStore store) = NewCache();
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);
#pragma warning disable CA2201 // The test needs the fatal exception the facade must never swallow.
        store.TryStoreFault = new OutOfMemoryException();
#pragma warning restore CA2201

        await Assert.ThrowsAsync<OutOfMemoryException>(async () =>
            await handle.GetOrCreateAsync(Question, 0, static (_, _) => new ValueTask<CachedResponse>(new CachedResponse("paid for")), cancellationToken: Ct));
    }

    [Fact]
    public async Task SetAsync_Surfaces_A_Store_Failure()
    {
        (SemdisCache cache, CountingStore store) = NewCache();
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);
        store.TryStoreFault = new InvalidOperationException("connection dropped");

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await handle.SetAsync(Question, new CachedResponse("answer"), cancellationToken: Ct));
    }

    [Fact]
    public async Task SetAsync_Does_Not_Read_The_Scope_Version_When_The_Caller_Supplies_It()
    {
        (SemdisCache cache, CountingStore store) = NewCache();
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);
        long version = await handle.GetScopeVersionAsync(Ct);
        int before = store.Count("GetScopeVersion");

        CacheEntry? entry = await handle.SetAsync(Question, new CachedResponse("answer"), new CacheEntryOptions { ExpectedScopeVersion = version }, Ct);

        Assert.NotNull(entry);
        Assert.Equal(before, store.Count("GetScopeVersion"));
    }

    [Fact]
    public async Task SetAsync_With_A_Supplied_Stale_Version_Is_Still_Rejected()
    {
        (SemdisCache cache, _) = NewCache();
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);
        long stale = await handle.GetScopeVersionAsync(Ct);
        await handle.InvalidateScopeAsync(Ct);

        Assert.Null(await handle.SetAsync(Question, new CachedResponse("answer"), new CacheEntryOptions { ExpectedScopeVersion = stale }, Ct));
    }

    [Fact]
    public async Task GetOrCreateAsync_Does_Not_Read_The_Scope_Version_When_The_Caller_Supplies_It()
    {
        (SemdisCache cache, CountingStore store) = NewCache();
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);
        long version = await handle.GetScopeVersionAsync(Ct);
        int before = store.Count("GetScopeVersion");

        await handle.GetOrCreateAsync(Question, 0, static (_, _) => new ValueTask<CachedResponse>(new CachedResponse("answer")), new CacheEntryOptions { ExpectedScopeVersion = version }, Ct);

        Assert.Equal(before, store.Count("GetScopeVersion"));
        Assert.True((await handle.GetAsync(Question, Ct)).IsHit);
    }

    [Fact]
    public async Task Without_A_Supplied_Version_SetAsync_And_GetOrCreateAsync_Read_It_Once()
    {
        (SemdisCache cache, CountingStore store) = NewCache();
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);

        await handle.SetAsync(Question, new CachedResponse("answer"), cancellationToken: Ct);
        await handle.GetOrCreateAsync("something new entirely", 0, static (_, _) => new ValueTask<CachedResponse>(new CachedResponse("x")), cancellationToken: Ct);

        Assert.Equal(2, store.Count("GetScopeVersion"));
    }

    /// <summary>Forwards to an inner store, counts calls by name, and can fail <c>TryStoreAsync</c>.</summary>
    private sealed class CountingStore(ISemdisStore inner) : ISemdisStore
    {
        private readonly List<string> _calls = [];

        public Exception? TryStoreFault { get; set; }

        public float SimilarityThreshold => inner.SimilarityThreshold;

        public int Count(string method) => _calls.Count(c => c == method);

        public ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default) => inner.GetStatsAsync(cancellationToken);

        public ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
            => inner.StoreAsync(scope, question, response, embedding, options, cancellationToken);

        public ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        {
            _calls.Add("TryStore");
            return TryStoreFault is { } fault ? throw fault : inner.TryStoreAsync(scope, question, response, embedding, options, cancellationToken);
        }

        public ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default)
            => inner.FindExactAsync(scope, question, cancellationToken);

        public ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
            => inner.FindSimilarAsync(scope, embedding, threshold, cancellationToken);

        public ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default)
        {
            _calls.Add("GetScopeVersion");
            return inner.GetScopeVersionAsync(scope, cancellationToken);
        }

        public ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default) => inner.RemoveAsync(scope, entryId, cancellationToken);

        public ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default) => inner.RemoveScopeAsync(scope, cancellationToken);

        public ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default) => inner.RemoveByTagAsync(scope, tag, cancellationToken);

        public ValueTask<int> CompactAsync(CancellationToken cancellationToken = default) => inner.CompactAsync(cancellationToken);
    }
}
