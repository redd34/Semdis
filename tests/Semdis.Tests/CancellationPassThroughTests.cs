using Semdis.InMemory;

namespace Semdis.Tests;

/// <summary>The facade hands the caller's cancellation token to every store call, and a cancelled token stops even the calls that used to ignore it.</summary>
public sealed class CancellationPassThroughTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (SemdisCache Cache, TokenRecordingStore Store) NewCache()
    {
        var store = new TokenRecordingStore(new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f }));
        return (new SemdisCache("faq", store, new CoverageCallbackEmbedder()), store);
    }

    [Fact]
    public async Task Every_Facade_Call_Passes_The_Callers_Token_To_The_Store_Except_Storing_A_Paid_Answer()
    {
        (SemdisCache cache, TokenRecordingStore store) = NewCache();
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        CancellationToken token = cts.Token;

        CacheEntry? entry = await handle.SetAsync("how do I return an item", new CachedResponse("portal"), new CacheEntryOptions { Tags = ["returns"] }, token);
        await handle.GetAsync("how do I return an item", token);
        await handle.GetAsync("return how do I an item", token);
        await handle.GetOrCreateAsync("something new entirely", 0, (_, _) => new ValueTask<CachedResponse>(new CachedResponse("x")), cancellationToken: token);
        await handle.GetScopeVersionAsync(token);
        await handle.RemoveAsync(entry!.Id, token);
        await handle.RemoveByTagAsync("returns", token);
        await handle.InvalidateScopeAsync(token);
        await cache.CompactAsync(token);

        string[] expected = ["GetScopeVersion", "TryStore", "FindExact", "FindExact", "FindSimilar", "GetScopeVersion", "FindExact", "FindSimilar", "TryStore", "GetScopeVersion", "Remove", "RemoveByTag", "RemoveScope", "Compact"];
        Assert.Equal(expected, store.Calls.Select(c => c.Method));
        // The one exception: once GetOrCreateAsync's factory has returned, the answer is stored without the caller's token.
        const int storeAfterFactory = 8;
        Assert.Equal(CancellationToken.None, store.Calls[storeAfterFactory].Token);
        Assert.All(store.Calls.Where((_, i) => i != storeAfterFactory), c => Assert.Equal(token, c.Token));
    }

    [Fact]
    public async Task A_Cancelled_Token_Stops_Remove_Invalidate_Compact_And_Version_Reads()
    {
        (SemdisCache cache, TokenRecordingStore store) = NewCache();
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);
        CacheEntry? entry = await handle.SetAsync("how do I return an item", new CachedResponse("portal"), new CacheEntryOptions { Tags = ["returns"] }, Ct);
        Assert.NotNull(entry);
        long version = await handle.GetScopeVersionAsync(Ct);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await handle.RemoveAsync(entry.Id, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await handle.RemoveByTagAsync("returns", cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await handle.InvalidateScopeAsync(cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await handle.GetScopeVersionAsync(cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await cache.CompactAsync(cts.Token));

        Assert.True((await handle.GetAsync("how do I return an item", Ct)).IsHit);
        Assert.Equal(version, await handle.GetScopeVersionAsync(Ct));
        Assert.Equal(1, (await store.GetStatsAsync(Ct)).EntryCount);
    }

    [Fact]
    public async Task GetAsync_Works_With_A_Store_That_Completes_Asynchronously()
    {
        var store = new YieldingExactStore(new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f }));
        var cache = new SemdisCache("faq", store, new CoverageCallbackEmbedder());
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);
        await handle.SetAsync("how do I return an item", new CachedResponse("portal"), cancellationToken: Ct);

        CacheLookupResult exact = await handle.GetAsync("how do I return an item", Ct);
        CacheLookupResult similar = await handle.GetAsync("return how do I an item", Ct);
        CacheLookupResult miss = await handle.GetAsync("completely unrelated shipping words", Ct);

        Assert.Equal(CacheMatchKind.Exact, exact.MatchKind);
        Assert.Equal(CacheMatchKind.Semantic, similar.MatchKind);
        Assert.False(miss.IsHit);
        Assert.Equal(3, store.ExactCalls);
    }

    /// <summary>An exact lookup that always completes asynchronously, as a network store's would.</summary>
    private sealed class YieldingExactStore(ISemdisStore inner) : ISemdisStore
    {
        public int ExactCalls { get; private set; }

        public float SimilarityThreshold => inner.SimilarityThreshold;

        public ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default) => inner.GetStatsAsync(cancellationToken);

        public ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
            => inner.StoreAsync(scope, question, response, embedding, options, cancellationToken);

        public ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
            => inner.TryStoreAsync(scope, question, response, embedding, options, cancellationToken);

        public async ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default)
        {
            ExactCalls++;
            await Task.Yield();
            return await inner.FindExactAsync(scope, question, cancellationToken);
        }

        public ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
            => inner.FindSimilarAsync(scope, embedding, threshold, cancellationToken);

        public ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default) => inner.GetScopeVersionAsync(scope, cancellationToken);

        public ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default) => inner.RemoveAsync(scope, entryId, cancellationToken);

        public ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default) => inner.RemoveScopeAsync(scope, cancellationToken);

        public ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default) => inner.RemoveByTagAsync(scope, tag, cancellationToken);

        public ValueTask<int> CompactAsync(CancellationToken cancellationToken = default) => inner.CompactAsync(cancellationToken);
    }

    /// <summary>Forwards to an inner store and records each call's name and token.</summary>
    private sealed class TokenRecordingStore(ISemdisStore inner) : ISemdisStore
    {
        public List<(string Method, CancellationToken Token)> Calls { get; } = [];

        public float SimilarityThreshold => inner.SimilarityThreshold;

        public ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default) => inner.GetStatsAsync(cancellationToken);

        public ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
            => Record("Store", inner.StoreAsync(scope, question, response, embedding, options, cancellationToken), cancellationToken);

        public ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
            => Record("TryStore", inner.TryStoreAsync(scope, question, response, embedding, options, cancellationToken), cancellationToken);

        public ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default)
            => Record("FindExact", inner.FindExactAsync(scope, question, cancellationToken), cancellationToken);

        public ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
            => Record("FindSimilar", inner.FindSimilarAsync(scope, embedding, threshold, cancellationToken), cancellationToken);

        public ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default)
            => Record("GetScopeVersion", inner.GetScopeVersionAsync(scope, cancellationToken), cancellationToken);

        public ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default)
            => Record("Remove", inner.RemoveAsync(scope, entryId, cancellationToken), cancellationToken);

        public ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default)
            => Record("RemoveScope", inner.RemoveScopeAsync(scope, cancellationToken), cancellationToken);

        public ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default)
            => Record("RemoveByTag", inner.RemoveByTagAsync(scope, tag, cancellationToken), cancellationToken);

        public ValueTask<int> CompactAsync(CancellationToken cancellationToken = default)
            => Record("Compact", inner.CompactAsync(cancellationToken), cancellationToken);

        private ValueTask<T> Record<T>(string method, ValueTask<T> call, CancellationToken token)
        {
            Calls.Add((method, token));
            return call;
        }
    }
}
