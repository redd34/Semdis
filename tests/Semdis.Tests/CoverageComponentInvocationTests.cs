using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Semdis.Tests;

/// <summary>T7: like ComponentAllocationTests, but through the DI facade, and it proves the injected components really ran.</summary>
public sealed class CoverageComponentInvocationTests
{
    [Fact]
    public async Task Injected_Components_Are_Invoked_And_Lookups_Stay_Allocation_Free()
    {
        var normalizer = new CoverageCountingNormalizer();
        var guard = new CoverageCountingGuard();
        var estimator = new CoverageCountingSizeEstimator();
        var index = new CoverageCountingIndexFactory();
        var policy = new CountingEvictionPolicy();
        using ServiceProvider sp = CoverageHelpers.Build(s =>
        {
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
            s.AddSemdis().AddCache("default", c => c
                .Configure(o => o.SimilarityThreshold = 0.9f)
                .UseNormalizer(_ => normalizer)
                .UseMatchGuard(_ => guard)
                .UseSizeEstimator(_ => estimator)
                .UseVectorIndex(_ => index)
                .UseEvictionPolicy(_ => policy));
        });
        var cache = (SemdisCache)sp.GetRequiredService<ISemdisCache>();
        CancellationToken ct = TestContext.Current.CancellationToken;
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);
        CacheEntry? stored = await handle.SetAsync("how do I return an item", new CachedResponse("portal"), cancellationToken: ct);
        Assert.NotNull(stored);

        // Every component took part in the store.
        Assert.True(normalizer.Calls > 0);
        Assert.True(estimator.Calls > 0);
        Assert.Equal(1, index.Adds);
        Assert.Equal(1, policy.Added);

        CacheScope scope = CoverageHelpers.Scope.Bind(cache.Embedder.Identity);
        ReadOnlyMemory<float> hitQuery = await cache.Embedder.EmbedAsync("return how do I an item", ct);
        ReadOnlyMemory<float> missQuery = await cache.Embedder.EmbedAsync("completely unrelated shipping words", ct);
        ISemdisStore store = cache.Store;
        for (int i = 0; i < 3; i++)
        {
            await store.FindExactAsync(scope, "how do I return an item", ct);
            await store.FindExactAsync(scope, "nothing like it", ct);
            await store.FindSimilarAsync(scope, hitQuery, cancellationToken: ct);
            await store.FindSimilarAsync(scope, missQuery, cancellationToken: ct);
        }

        int scansBefore = index.Scans;
        int guardBefore = guard.Calls;
        long before = GC.GetAllocatedBytesForCurrentThread();
        CacheLookupResult exactHit = await store.FindExactAsync(scope, "how do I return an item", ct);
        CacheLookupResult exactMiss = await store.FindExactAsync(scope, "nothing like it", ct);
        CacheLookupResult similarHit = await store.FindSimilarAsync(scope, hitQuery, cancellationToken: ct);
        CacheLookupResult similarMiss = await store.FindSimilarAsync(scope, missQuery, cancellationToken: ct);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(exactHit.IsHit);
        Assert.False(exactMiss.IsHit);
        Assert.True(similarHit.IsHit);
        Assert.False(similarMiss.IsHit);
        Assert.Equal(0, allocated);
        Assert.True(index.Scans > scansBefore); // the injected index served the similarity scans
        Assert.True(guard.Calls > guardBefore); // and the guard vetted the candidate
    }
}
