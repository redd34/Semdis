using System.Diagnostics.CodeAnalysis;

namespace Semdis.InMemory.Tests;

/// <summary>Lookups stay allocation-free when every replaceable component is wired through the composition seam.</summary>
public sealed class ComponentAllocationTests
{
    [Fact]
    public void Lookups_Allocate_Zero_Bytes_With_Guard_Observing_Policy_And_Gated_Index()
    {
        var gate = new GatedVectorIndexFactory { OnScan = static () => { } };
        InMemoryStore cache = TestData.Cache(components: new InMemoryStoreComponents
        {
            VectorIndexFactory = gate,
            MatchGuard = new AcceptAllGuard(),
            EvictionPolicy = new ObservingPolicy(),
            SizeEstimator = new DefaultSizeEstimator(),
            Normalizer = new UnicodeQuestionNormalizer(ignoreCase: true),
        });
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, new CacheEntryOptions { TimeToLive = TimeSpan.FromHours(1) });
        float[] query = TestData.ReturnParaphraseVector;
        float[] far = TestData.UnrelatedVector;

        for (int i = 0; i < 3; i++)
        {
            cache.FindExact(scope, TestData.ReturnQuestion);
            cache.FindExact(scope, "nothing like it");
            cache.FindSimilar(scope, query);
            cache.FindSimilar(scope, far);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        CacheLookupResult exactHit = cache.FindExact(scope, TestData.ReturnQuestion);
        CacheLookupResult exactMiss = cache.FindExact(scope, "nothing like it");
        CacheLookupResult similarHit = cache.FindSimilar(scope, query);
        CacheLookupResult similarMiss = cache.FindSimilar(scope, far);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(exactHit.IsHit);
        Assert.False(exactMiss.IsHit);
        Assert.True(similarHit.IsHit);
        Assert.False(similarMiss.IsHit);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public async Task Async_Adapters_Complete_Synchronously_And_Allocate_Zero_Bytes_On_Hits_And_Misses()
    {
        var gate = new GatedVectorIndexFactory { OnScan = static () => { } };
        InMemoryStore cache = TestData.Cache(components: new InMemoryStoreComponents
        {
            VectorIndexFactory = gate,
            MatchGuard = new AcceptAllGuard(),
            EvictionPolicy = new ObservingPolicy(),
            SizeEstimator = new DefaultSizeEstimator(),
            Normalizer = new UnicodeQuestionNormalizer(ignoreCase: true),
        });
        CacheScope scope = TestData.Scope();
        ReadOnlyMemory<float> query = TestData.ReturnParaphraseVector;
        ReadOnlyMemory<float> far = TestData.UnrelatedVector;
        CancellationToken ct = TestContext.Current.CancellationToken;
        await cache.StoreAsync(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, new CacheEntryOptions { TimeToLive = TimeSpan.FromHours(1) }, ct);

        for (int i = 0; i < 3; i++)
        {
            await cache.FindExactAsync(scope, TestData.ReturnQuestion, ct);
            await cache.FindExactAsync(scope, "nothing like it", ct);
            await cache.FindSimilarAsync(scope, query, cancellationToken: ct);
            await cache.FindSimilarAsync(scope, far, cancellationToken: ct);
            await cache.GetScopeVersionAsync(scope, ct);
        }

        // Awaiting a task that has not completed would allocate (and could move threads), so zero bytes also proves the adapters completed synchronously.
        int thread = Environment.CurrentManagedThreadId;
        long before = GC.GetAllocatedBytesForCurrentThread();
        CacheLookupResult exactHit = await cache.FindExactAsync(scope, TestData.ReturnQuestion, ct);
        CacheLookupResult exactMiss = await cache.FindExactAsync(scope, "nothing like it", ct);
        CacheLookupResult similarHit = await cache.FindSimilarAsync(scope, query, cancellationToken: ct);
        CacheLookupResult similarMiss = await cache.FindSimilarAsync(scope, far, cancellationToken: ct);
        long version = await cache.GetScopeVersionAsync(scope, ct);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(thread, Environment.CurrentManagedThreadId);
        Assert.True(exactHit.IsHit);
        Assert.False(exactMiss.IsHit);
        Assert.True(similarHit.IsHit);
        Assert.False(similarMiss.IsHit);
        Assert.True(version >= 0);
        Assert.Equal(0, allocated);
    }

    private sealed class AcceptAllGuard : IMatchGuard
    {
        public bool Accept(in MatchCandidate candidate) => candidate.Score > 0f;
    }

    private sealed class ObservingPolicy : IEvictionPolicy
    {
        private readonly ClockEvictionPolicy _inner = new();

        public bool ObservesAccess => true;

        public int Length => _inner.Length;

        public void OnAdded(CacheEntry entry, int liveCount) => _inner.OnAdded(entry, liveCount);

        public void OnAccessed(CacheEntry entry)
        {
        }

        public bool TryTakeVictim(ref CacheEntry? justAdded, ref int reprieveBudget, [NotNullWhen(true)] out CacheEntry? victim) =>
            _inner.TryTakeVictim(ref justAdded, ref reprieveBudget, out victim);

        public void Compact() => _inner.Compact();
    }
}
