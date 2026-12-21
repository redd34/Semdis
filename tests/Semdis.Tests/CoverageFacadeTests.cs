using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Semdis.Tests;

/// <summary>T2 and T3: the facade verbs, end to end through the engine.</summary>
public sealed class CoverageFacadeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (ServiceProvider Sp, FakeEmbeddingGenerator Generator, CoverageTimeProvider Time, ISemdisScopedCache Handle) Setup(TimeSpan? ttl = null)
    {
        var generator = new FakeEmbeddingGenerator();
        var time = new CoverageTimeProvider();
        ServiceProvider sp = CoverageHelpers.Build(s =>
        {
            s.AddSingleton<TimeProvider>(time);
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(generator);
            s.AddSemdis().AddCache("default", c => c.Configure(o => { o.SimilarityThreshold = 0.9f; o.TimeToLive = ttl; }));
        });
        return (sp, generator, time, sp.GetRequiredService<ISemdisCache>().ForScope(CoverageHelpers.Scope));
    }

    [Fact]
    public async Task GetOrCreate_Similar_Hit_Skips_The_Factory_And_Embeds_Once()
    {
        (ServiceProvider sp, FakeEmbeddingGenerator generator, _, ISemdisScopedCache handle) = Setup();
        using ServiceProvider owned = sp;
        await handle.SetAsync("how do I return an item", new CachedResponse("portal"), cancellationToken: Ct);
        Assert.Equal(1, generator.Calls);

        int factoryCalls = 0;
        CachedResponse response = await handle.GetOrCreateAsync("return how do I an item", 0, (_, _) =>
        {
            factoryCalls++;
            return new ValueTask<CachedResponse>(new CachedResponse("fresh"));
        }, cancellationToken: Ct);

        Assert.Equal("portal", response.Text);
        Assert.Equal(0, factoryCalls);
        Assert.Equal(2, generator.Calls); // exactly one embedding for the similar lookup
        CacheLookupResult hit = await handle.GetAsync("return how do I an item", Ct);
        Assert.False(hit.IsHit && hit.Entry.Response.Text == "fresh"); // nothing was stored by the similar hit
    }

    [Fact]
    public async Task SetAsync_And_GetOrCreate_Round_Trip_Ttl_Tags_And_Expected_Scope_Version()
    {
        (ServiceProvider sp, _, CoverageTimeProvider time, ISemdisScopedCache handle) = Setup();
        using ServiceProvider owned = sp;

        CacheEntry? set = await handle.SetAsync("question one", new CachedResponse("a1"), new CacheEntryOptions
        {
            TimeToLive = TimeSpan.FromSeconds(30),
            Tags = ["billing", "v1"],
            ExpectedScopeVersion = await handle.GetScopeVersionAsync(Ct),
        }, Ct);
        Assert.NotNull(set);
        Assert.Equal(["billing", "v1"], set.Tags);
        Assert.Equal(time.GetUtcNow() + TimeSpan.FromSeconds(30), set.ExpiresAt);

        await handle.GetOrCreateAsync("refund policy details", 0, (_, _) => new ValueTask<CachedResponse>(new CachedResponse("a2")), new CacheEntryOptions
        {
            TimeToLive = TimeSpan.FromSeconds(60),
            Tags = ["billing"],
        }, Ct);
        CacheLookupResult two = await handle.GetAsync("refund policy details", Ct);
        Assert.True(two.IsHit);
        Assert.Equal(["billing"], two.Entry.Tags);
        Assert.Equal(time.GetUtcNow() + TimeSpan.FromSeconds(60), two.Entry.ExpiresAt);

        Assert.Equal(2, await handle.RemoveByTagAsync("billing", Ct));
        Assert.False((await handle.GetAsync("question one", Ct)).IsHit);

        // A stale expected version is rejected by SetAsync.
        long stale = await handle.GetScopeVersionAsync(Ct);
        await handle.InvalidateScopeAsync(Ct);
        Assert.Null(await handle.SetAsync("question three", new CachedResponse("a3"), new CacheEntryOptions { ExpectedScopeVersion = stale }, Ct));
        Assert.False((await handle.GetAsync("question three", Ct)).IsHit);
        Assert.NotNull(await handle.SetAsync("question three", new CachedResponse("a3"), new CacheEntryOptions { ExpectedScopeVersion = await handle.GetScopeVersionAsync(Ct) }, Ct));
    }

    [Fact]
    public async Task GetOrCreate_Honours_A_Stale_Expected_Scope_Version_By_Not_Storing()
    {
        (ServiceProvider sp, _, _, ISemdisScopedCache handle) = Setup();
        using ServiceProvider owned = sp;
        long stale = await handle.GetScopeVersionAsync(Ct);
        await handle.InvalidateScopeAsync(Ct);

        CachedResponse response = await handle.GetOrCreateAsync("late question", 0, (_, _) => new ValueTask<CachedResponse>(new CachedResponse("x")), new CacheEntryOptions { ExpectedScopeVersion = stale }, Ct);

        Assert.Equal("x", response.Text);
        Assert.False((await handle.GetAsync("late question", Ct)).IsHit);
    }

    [Fact]
    public async Task RemoveAsync_Removes_One_Entry_By_Id_And_Reports_Whether_It_Existed()
    {
        (ServiceProvider sp, _, _, ISemdisScopedCache handle) = Setup();
        using ServiceProvider owned = sp;
        CacheEntry? entry = await handle.SetAsync("remove me", new CachedResponse("r"), cancellationToken: Ct);
        await handle.SetAsync("keep me please", new CachedResponse("k"), cancellationToken: Ct);
        Assert.NotNull(entry);

        Assert.True(await handle.RemoveAsync(entry.Id, Ct));
        Assert.False(await handle.RemoveAsync(entry.Id, Ct));
        Assert.False(await handle.RemoveAsync(Guid.NewGuid(), Ct));
        Assert.False((await handle.GetAsync("remove me", Ct)).IsHit);
        Assert.True((await handle.GetAsync("keep me please", Ct)).IsHit);
    }

    [Fact]
    public async Task RemoveByTag_Counts_Matches_Only_In_This_Scope_And_Unknown_Tag_Is_Zero()
    {
        (ServiceProvider sp, _, _, ISemdisScopedCache handle) = Setup();
        using ServiceProvider owned = sp;
        ISemdisScopedCache other = sp.GetRequiredService<ISemdisCache>().ForScope(CoverageHelpers.Scope with { TenantId = "fabrikam" });
        await handle.SetAsync("tagged one", new CachedResponse("1"), new CacheEntryOptions { Tags = ["t"] }, Ct);
        await handle.SetAsync("untagged two", new CachedResponse("2"), cancellationToken: Ct);
        await other.SetAsync("tagged one", new CachedResponse("o"), new CacheEntryOptions { Tags = ["t"] }, Ct);

        Assert.Equal(0, await handle.RemoveByTagAsync("nope", Ct));
        Assert.Equal(1, await handle.RemoveByTagAsync("t", Ct));
        Assert.True((await handle.GetAsync("untagged two", Ct)).IsHit);
        Assert.True((await other.GetAsync("tagged one", Ct)).IsHit);
    }

    [Fact]
    public async Task InvalidateScope_Drops_Only_This_Scope_And_Bumps_The_Version()
    {
        (ServiceProvider sp, _, _, ISemdisScopedCache handle) = Setup();
        using ServiceProvider owned = sp;
        ISemdisScopedCache other = sp.GetRequiredService<ISemdisCache>().ForScope(CoverageHelpers.Scope with { TenantId = "fabrikam" });
        await handle.SetAsync("one", new CachedResponse("1"), cancellationToken: Ct);
        await handle.SetAsync("two words here", new CachedResponse("2"), cancellationToken: Ct);
        await other.SetAsync("one", new CachedResponse("o"), cancellationToken: Ct);
        long before = await handle.GetScopeVersionAsync(Ct);

        Assert.Equal(2, await handle.InvalidateScopeAsync(Ct));

        Assert.True(await handle.GetScopeVersionAsync(Ct) > before);
        Assert.False((await handle.GetAsync("one", Ct)).IsHit);
        Assert.True((await other.GetAsync("one", Ct)).IsHit);
        Assert.Equal(0, await handle.InvalidateScopeAsync(Ct));
    }

    [Fact]
    public async Task CompactAsync_Removes_Expired_Entries_And_Reports_The_Count()
    {
        (ServiceProvider sp, _, CoverageTimeProvider time, ISemdisScopedCache handle) = Setup(ttl: TimeSpan.FromSeconds(10));
        using ServiceProvider owned = sp;
        ISemdisCache cache = sp.GetRequiredService<ISemdisCache>();
        await handle.SetAsync("expiring one", new CachedResponse("1"), cancellationToken: Ct);
        await handle.SetAsync("expiring two words", new CachedResponse("2"), cancellationToken: Ct);
        await handle.SetAsync("lasting entry", new CachedResponse("3"), new CacheEntryOptions { TimeToLive = TimeSpan.FromHours(1) }, Ct);

        Assert.Equal(0, await cache.CompactAsync(Ct));
        time.Advance(TimeSpan.FromSeconds(11));
        Assert.Equal(2, await cache.CompactAsync(Ct));
        Assert.Equal(1, (await ((SemdisCache)cache).Store.GetStatsAsync(Ct)).EntryCount);
        Assert.True((await handle.GetAsync("lasting entry", Ct)).IsHit);
    }

    [Fact]
    public async Task GetOrCreate_On_A_Previously_Invalidated_Scope_Still_Stores()
    {
        (ServiceProvider sp, _, _, ISemdisScopedCache handle) = Setup();
        using ServiceProvider owned = sp;
        await handle.SetAsync("seed", new CachedResponse("s"), cancellationToken: Ct);
        await handle.InvalidateScopeAsync(Ct);
        Assert.True(await handle.GetScopeVersionAsync(Ct) > 0);

        await handle.GetOrCreateAsync("after invalidation", 0, (_, _) => new ValueTask<CachedResponse>(new CachedResponse("fresh")), cancellationToken: Ct);

        CacheLookupResult hit = await handle.GetAsync("after invalidation", Ct);
        Assert.True(hit.IsHit);
        Assert.Equal("fresh", hit.Entry.Response.Text);
    }

    [Fact]
    public async Task SetAsync_Does_Not_Store_When_The_Embedder_Invalidates_The_Scope_During_EmbedAsync()
    {
        var embedder = new CoverageCallbackEmbedder();
        ISemdisCache cache = SemdisCache.Create("default", b => b.Configure(o => o.SimilarityThreshold = 0.9f).UseEmbedder(_ => embedder));
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);
        embedder.OnEmbed = async token => await handle.InvalidateScopeAsync(token);

        CacheEntry? stored = await handle.SetAsync("raced question", new CachedResponse("stale"), cancellationToken: Ct);

        Assert.Null(stored);
        embedder.OnEmbed = null;
        Assert.False((await handle.GetAsync("raced question", Ct)).IsHit);
        Assert.Equal(0, (await ((SemdisCache)cache).Store.GetStatsAsync(Ct)).EntryCount);
    }

    [Fact]
    public async Task GetOrCreate_Does_Not_Store_When_The_Embedder_Invalidates_The_Scope_During_EmbedAsync()
    {
        var embedder = new CoverageCallbackEmbedder();
        ISemdisCache cache = SemdisCache.Create("default", b => b.Configure(o => o.SimilarityThreshold = 0.9f).UseEmbedder(_ => embedder));
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);
        embedder.OnEmbed = async token => await handle.InvalidateScopeAsync(token);

        CachedResponse response = await handle.GetOrCreateAsync("raced question", 0, (_, _) => new ValueTask<CachedResponse>(new CachedResponse("stale")), cancellationToken: Ct);

        Assert.Equal("stale", response.Text);
        Assert.Equal(0, (await ((SemdisCache)cache).Store.GetStatsAsync(Ct)).EntryCount);
    }
}
