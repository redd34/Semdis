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
