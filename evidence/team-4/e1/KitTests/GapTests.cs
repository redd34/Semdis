using Semdis.Abstractions.Caching;
using Semdis.Testing.Conformance;

namespace KitGaps;

/// <summary>The four tests the kit is missing. They use only the protected helpers the kit already exposes.</summary>
public abstract class GapTests : SemdisStoreConformanceTests
{
    [Fact]
    public async Task Gap_VectorsThatAreNotUnitLengthAreScoredByCosine()
    {
        var store = CreateStore();
        float[] unrelated = VectorAt(0.2f); // cosine 0.2 to the query
        for (int i = 0; i < unrelated.Length; i++) { unrelated[i] *= 10f; } // same direction, length 10
        await PutAsync(store, ScopeFor(), "stored", unrelated);

        AssertMiss(await store.FindSimilarAsync(ScopeFor(), Axis(), cancellationToken: Token));
    }

    [Fact]
    public async Task Gap_ReplacingAnEntryReplacesItsTags()
    {
        var store = CreateStore();
        await PutAsync(store, ScopeFor(), "q", Axis(), new CacheEntryOptions { Tags = ["old"] });
        await PutAsync(store, ScopeFor(), "q", Axis(), new CacheEntryOptions { Tags = ["new"] });

        Assert.Equal(1, await store.RemoveByTagAsync(ScopeFor(), "new", Token));
    }

    [Fact]
    public async Task Gap_ReplacingAnEntryReplacesItsTimeToLive()
    {
        var store = CreateStore();
        await PutAsync(store, ScopeFor(), "q", Axis(), new CacheEntryOptions { TimeToLive = TimeSpan.FromDays(30) });
        await PutAsync(store, ScopeFor(), "q", Axis(), new CacheEntryOptions { TimeToLive = TimeSpan.FromMinutes(1) });
        Clock.Advance(TimeSpan.FromMinutes(2));

        AssertMiss(await store.FindExactAsync(ScopeFor(), "q", Token));
    }

    [Fact]
    public async Task Gap_AnExpiredCloserEntryDoesNotHideALiveOne()
    {
        var store = CreateStore();
        await PutAsync(store, ScopeFor(), "live", VectorAt(0.95f));
        await PutAsync(store, ScopeFor(), "expiring", Axis(), new CacheEntryOptions { TimeToLive = TimeSpan.FromMinutes(1) });
        Clock.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal("live", (await store.FindSimilarAsync(ScopeFor(), Axis(), cancellationToken: Token)).Entry?.Question);
    }
}
