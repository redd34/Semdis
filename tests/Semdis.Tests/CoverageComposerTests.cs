using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Semdis.Tests;

/// <summary>T4: SemdisCacheOptions mapped onto the store by CacheComposer, observed through the facade.</summary>
public sealed class CoverageComposerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ServiceProvider Build(CoverageTimeProvider? time, Action<ISemdisCacheBuilder> configure) =>
        CoverageHelpers.Build(s =>
        {
            if (time is not null)
            {
                s.AddSingleton<TimeProvider>(time);
            }

            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
            s.AddSemdis().AddCache("default", configure);
        });

    private static ISemdisScopedCache Handle(ServiceProvider sp) => sp.GetRequiredService<ISemdisCache>().ForScope(CoverageHelpers.Scope);

    private static ISemdisStore Store(ServiceProvider sp) => ((SemdisCache)sp.GetRequiredService<ISemdisCache>()).Store;

    [Fact]
    public async Task TimeToLive_Uses_The_Registered_TimeProvider()
    {
        var time = new CoverageTimeProvider();
        using ServiceProvider sp = Build(time, c => c.Configure(o => { o.SimilarityThreshold = 0.9f; o.TimeToLive = TimeSpan.FromMinutes(1); }));
        ISemdisScopedCache handle = Handle(sp);
        CacheEntry? entry = await handle.SetAsync("ttl question", new CachedResponse("a"), cancellationToken: Ct);
        Assert.Equal(time.GetUtcNow() + TimeSpan.FromMinutes(1), entry?.ExpiresAt);

        time.Advance(TimeSpan.FromSeconds(59));
        Assert.True((await handle.GetAsync("ttl question", Ct)).IsHit);
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.False((await handle.GetAsync("ttl question", Ct)).IsHit);
    }

    [Fact]
    public async Task No_TimeToLive_Means_Entries_Never_Expire()
    {
        var time = new CoverageTimeProvider();
        using ServiceProvider sp = Build(time, c => c.Configure(o => o.SimilarityThreshold = 0.9f));
        ISemdisScopedCache handle = Handle(sp);
        CacheEntry? entry = await handle.SetAsync("forever", new CachedResponse("a"), cancellationToken: Ct);

        Assert.Null(entry?.ExpiresAt);
        time.Advance(TimeSpan.FromDays(3650));
        Assert.True((await handle.GetAsync("forever", Ct)).IsHit);
    }

    [Fact]
    public async Task MaxEntryBytes_Rejects_Oversized_Entries_Through_The_Facade()
    {
        using ServiceProvider sp = Build(null, c => c.Configure(o => { o.SimilarityThreshold = 0.9f; o.Limits.MaxEntryBytes = 600; }));
        ISemdisScopedCache handle = Handle(sp);

        Assert.NotNull(await handle.SetAsync("small", new CachedResponse("ok"), cancellationToken: Ct));
        Assert.Null(await handle.SetAsync("big", new CachedResponse(new string('x', 10_000)), cancellationToken: Ct));
        Assert.Equal(1, (await Store(sp).GetStatsAsync(Ct)).EntryCount);
        Assert.False((await handle.GetAsync("big", Ct)).IsHit);
    }

    [Fact]
    public async Task MaxBytes_Bounds_The_Total_And_Evicts_To_Make_Room()
    {
        // Calibrate: one entry of this shape costs N bytes; allow a bit more than one.
        using ServiceProvider probe = Build(null, c => c.Configure(o => o.SimilarityThreshold = 0.99f));
        await Handle(probe).SetAsync("aaa one", new CachedResponse("answer aaa"), cancellationToken: Ct);
        long one = (await Store(probe).GetStatsAsync(Ct)).EstimatedBytes;
        Assert.True(one > 0);

        using ServiceProvider sp = Build(null, c => c.Configure(o => { o.SimilarityThreshold = 0.99f; o.Limits.MaxBytes = one + (one / 2); }));
        ISemdisScopedCache handle = Handle(sp);
        await handle.SetAsync("aaa one", new CachedResponse("answer aaa"), cancellationToken: Ct);
        await handle.SetAsync("bbb two", new CachedResponse("answer bbb"), cancellationToken: Ct);

        Assert.Equal(1, (await Store(sp).GetStatsAsync(Ct)).EntryCount);
        Assert.True((await Store(sp).GetStatsAsync(Ct)).EstimatedBytes <= one + (one / 2));
    }

    [Fact]
    public async Task MaxEntries_Evicts_Beyond_The_Limit()
    {
        using ServiceProvider sp = Build(null, c => c.Configure(o => { o.SimilarityThreshold = 0.99f; o.Limits.MaxEntries = 2; }));
        ISemdisScopedCache handle = Handle(sp);
        foreach (string q in new[] { "aaa one", "bbb two", "ccc three" })
        {
            await handle.SetAsync(q, new CachedResponse(q), cancellationToken: Ct);
        }

        Assert.Equal(2, (await Store(sp).GetStatsAsync(Ct)).EntryCount);
    }

    [Theory]
    [InlineData(ExactMatchMode.Normalized, false, CacheMatchKind.Semantic)]
    [InlineData(ExactMatchMode.NormalizedIgnoreCase, true, CacheMatchKind.Exact)]
    [InlineData(ExactMatchMode.Ordinal, false, CacheMatchKind.Semantic)]
    public async Task ExactMatch_Mode_Controls_Case_Folding_Of_The_Exact_Path(ExactMatchMode mode, bool exactExpected, CacheMatchKind expectedKind)
    {
        using ServiceProvider sp = Build(null, c => c.Configure(o => { o.SimilarityThreshold = 0.9f; o.ExactMatch = mode; }));
        ISemdisScopedCache handle = Handle(sp);
        await handle.SetAsync("Reset My Password", new CachedResponse("link"), cancellationToken: Ct);

        CacheLookupResult result = await handle.GetAsync("reset my password", Ct);

        // The fake embedder lower-cases, so a case-sensitive exact path still ends in a semantic hit.
        Assert.True(result.IsHit);
        Assert.Equal(expectedKind, result.MatchKind);
        Assert.Equal(exactExpected, result.MatchKind == CacheMatchKind.Exact);
    }

    [Fact]
    public async Task Ordinal_Mode_Does_Not_Collapse_Whitespace_But_Normalized_Does()
    {
        using ServiceProvider ordinal = Build(null, c => c.Configure(o => { o.SimilarityThreshold = 0.9f; o.ExactMatch = ExactMatchMode.Ordinal; }));
        using ServiceProvider normalized = Build(null, c => c.Configure(o => { o.SimilarityThreshold = 0.9f; o.ExactMatch = ExactMatchMode.Normalized; }));
        foreach (ServiceProvider sp in new[] { ordinal, normalized })
        {
            await Handle(sp).SetAsync("reset my password", new CachedResponse("link"), cancellationToken: Ct);
        }

        Assert.Equal(CacheMatchKind.Semantic, (await Handle(ordinal).GetAsync("reset my  password", Ct)).MatchKind);
        Assert.Equal(CacheMatchKind.Exact, (await Handle(normalized).GetAsync("reset my  password", Ct)).MatchKind);
    }

    [Fact]
    public async Task A_Custom_Normalizer_And_Guard_Are_Used_By_The_Facade()
    {
        var normalizer = new CoverageCountingNormalizer();
        var guard = new CoverageCountingGuard();
        using ServiceProvider sp = Build(null, c => c
            .Configure(o => o.SimilarityThreshold = 0.9f)
            .UseNormalizer(_ => normalizer)
            .UseMatchGuard(_ => guard));
        ISemdisScopedCache handle = Handle(sp);
        await handle.SetAsync("Reset My Password", new CachedResponse("link"), cancellationToken: Ct);
        Assert.True(normalizer.Calls > 0);

        // The custom normalizer ignores case: an exact hit that never reaches the guard.
        Assert.Equal(CacheMatchKind.Exact, (await handle.GetAsync("reset my password", Ct)).MatchKind);
        Assert.Equal(0, guard.Calls);

        // A semantic candidate reaches the guard, and a rejecting guard turns it into a miss.
        Assert.True((await handle.GetAsync("password my reset", Ct)).IsHit);
        Assert.True(guard.Calls > 0);
        guard.Reject = true;
        Assert.False((await handle.GetAsync("password my reset", Ct)).IsHit);
    }
}
