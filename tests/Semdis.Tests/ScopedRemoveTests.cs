using Semdis.InMemory;

namespace Semdis.Tests;

/// <summary>A handle bound to one scope can only remove entries of that scope.</summary>
public sealed class ScopedRemoveTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SemdisScope s_tenantB = new()
    {
        TenantId = "fabrikam",
        AuthorizationScope = "role:customer",
        KnowledgeRevision = "kb-1",
        RequestContext = "faq:v1",
    };

    private static SemdisCache NewCache() =>
        new("faq", new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f }), new CoverageCallbackEmbedder());

    [Fact]
    public async Task RemoveAsync_With_Another_Scopes_Entry_Id_Removes_Nothing_And_Leaves_Its_Version_Alone()
    {
        SemdisCache cache = NewCache();
        ISemdisScopedCache a = cache.ForScope(CoverageHelpers.Scope);
        ISemdisScopedCache b = cache.ForScope(s_tenantB);
        CacheEntry? entryB = await b.SetAsync("how do I return an item", new CachedResponse("portal"), cancellationToken: Ct);
        Assert.NotNull(entryB);
        long versionB = await b.GetScopeVersionAsync(Ct);

        Assert.False(await a.RemoveAsync(entryB.Id, Ct));

        Assert.True((await b.GetAsync("how do I return an item", Ct)).IsHit);
        Assert.Equal(versionB, await b.GetScopeVersionAsync(Ct));
        Assert.Equal(1, (await cache.Store.GetStatsAsync(Ct)).EntryCount);
    }

    [Fact]
    public async Task RemoveAsync_With_Its_Own_Entry_Id_Removes_It_And_Changes_Its_Version()
    {
        SemdisCache cache = NewCache();
        ISemdisScopedCache a = cache.ForScope(CoverageHelpers.Scope);
        CacheEntry? entry = await a.SetAsync("how do I return an item", new CachedResponse("portal"), cancellationToken: Ct);
        Assert.NotNull(entry);
        long before = await a.GetScopeVersionAsync(Ct);

        Assert.True(await a.RemoveAsync(entry.Id, Ct));
        Assert.False(await a.RemoveAsync(entry.Id, Ct));

        Assert.False((await a.GetAsync("how do I return an item", Ct)).IsHit);
        Assert.NotEqual(before, await a.GetScopeVersionAsync(Ct));
    }
}
