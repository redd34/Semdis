using Semdis.Testing.SampleProvider;

namespace Semdis.Tests;

/// <summary>A provider built only on Semdis.Abstractions, whose every call completes asynchronously, works end to end through the facade.</summary>
public sealed class SampleProviderFacadeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetOrCreate_SemanticHit_Invalidate_And_Late_Write_Work_Through_The_Facade()
    {
        using var generator = new FakeEmbeddingGenerator();
        ISemdisCache cache = SemdisCache.Create("faq", b => b.Configure(o => o.SimilarityThreshold = 0.9f).UseEmbeddingGenerator(generator).UseStore(new SampleStoreFactory()));
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);
        int calls = 0;
        ValueTask<CachedResponse> Answer(string text)
        {
            calls++;
            return new ValueTask<CachedResponse>(new CachedResponse(text));
        }

        CachedResponse first = await handle.GetOrCreateAsync("how do I return an item", "portal", (text, _) => Answer(text), cancellationToken: Ct);
        CachedResponse again = await handle.GetOrCreateAsync("how do I return an item", "unused", (text, _) => Answer(text), cancellationToken: Ct);
        CacheLookupResult similar = await handle.GetAsync("return how do I an item", Ct);

        Assert.IsType<SampleStore>(Assert.IsAssignableFrom<ISemdisCacheEngine>(cache).Store);
        Assert.Equal(("portal", "portal", 1), (first.Text, again.Text, calls));
        Assert.Equal(CacheMatchKind.Semantic, similar.MatchKind);
        Assert.Equal("portal", similar.Entry?.Response.Text);

        // The scope is invalidated while the answer is computed: the caller gets it, but it is not cached.
        CachedResponse late = await handle.GetOrCreateAsync(
            "where is my order",
            handle,
            async (h, ct) =>
            {
                await h.InvalidateScopeAsync(ct);
                return new CachedResponse("late");
            },
            cancellationToken: Ct);

        Assert.Equal("late", late.Text);
        Assert.False((await handle.GetAsync("where is my order", Ct)).IsHit);
        Assert.False((await handle.GetAsync("how do I return an item", Ct)).IsHit);
    }
}
