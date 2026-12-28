using Microsoft.Extensions.AI;
using Semdis.Embeddings;
using Semdis.Resilience;

namespace Semdis.Tests;

/// <summary><c>SetManyAsync</c>: loads many answers with few calls to the model, and never pairs a question with a wrong vector or stale data.</summary>
public sealed class SetManyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ISemdisScopedCache NewCache(IEmbedder embedder, long? maxEntryBytes = null) => SemdisCache.Create("faq", b => b
        .Configure(o => { o.SimilarityThreshold = 0.9999f; o.Limits.MaxEntryBytes = maxEntryBytes; })
        .UseEmbedder(_ => embedder)).ForScope(CoverageHelpers.Scope);

    [Fact]
    public async Task Questions_Are_Embedded_In_Batches_Also_Behind_A_Circuit_Breaker_And_Every_One_Hits_Its_Own_Answer()
    {
        using var generator = new BatchCountingGenerator();
        var embedder = new CircuitBreakerEmbedder(new MeaiEmbedder(generator, new EmbedderIdentity("fake-8d", 8)), "faq", new SemdisCircuitBreakerOptions());
        ISemdisScopedCache cache = NewCache(embedder);

        CacheSeedResult result = await cache.SetManyAsync([.. Enumerable.Range(0, 130).Select(i => new CacheSeed($"question {i}", new CachedResponse($"answer {i}")))], Ct);

        Assert.Equal(130, result.Stored);
        Assert.Empty(result.Rejected);
        Assert.Equal([64, 64, 2], generator.Batches);
        for (int i = 0; i < 130; i++)
        {
            CacheEntry entry = Assert.IsType<CacheEntry>((await cache.GetAsync($"question {i}", Ct)).Entry);
            Assert.Equal($"answer {i}", entry.Response.Text);
            ReadOnlyMemory<float> vector = await embedder.EmbedAsync(entry.Question, Ct);
            Assert.Equal(EmbeddingValidator.CreateNormalizedCopy(vector.Span, vector.Length, nameof(vector)), entry.Embedding.ToArray());
        }
    }

    [Fact]
    public async Task Every_Phrasing_Returns_The_Answer_And_A_Tag_Removes_Them_Together()
    {
        ISemdisScopedCache cache = NewCache(new CoverageCallbackEmbedder()); // has only EmbedAsync

        CacheSeedResult result = await cache.SetManyAsync([new CacheSeed(["how do I return an item", "return policy"], new CachedResponse("portal")) { Options = new CacheEntryOptions { Tags = ["seed"] } }], Ct);

        Assert.Equal(2, result.Stored);
        Assert.Equal("portal", (await cache.GetAsync("how do I return an item", Ct)).Entry?.Response.Text);
        Assert.Equal("portal", (await cache.GetAsync("return policy", Ct)).Entry?.Response.Text);
        Assert.Equal(2, await cache.RemoveByTagAsync("seed", Ct));
    }

    [Fact]
    public async Task An_Entry_That_Is_Too_Large_Is_Reported_And_The_Others_Are_Stored()
    {
        ISemdisScopedCache cache = NewCache(new CoverageCallbackEmbedder(), maxEntryBytes: 2_000);

        CacheSeedResult result = await cache.SetManyAsync([new CacheSeed("big one", new CachedResponse(new string('x', 5_000))), new CacheSeed("small", new CachedResponse("ok"))], Ct);

        Assert.Equal(1, result.Stored);
        CacheSeedRejection rejection = Assert.Single(result.Rejected);
        Assert.Equal(("big one", StoreStatus.RejectedTooLarge), (rejection.Question, rejection.Status));
        Assert.True((await cache.GetAsync("small", Ct)).IsHit);
    }

    [Fact]
    public async Task An_Invalidation_During_The_Load_Refuses_The_Rest()
    {
        var embedder = new CoverageCallbackEmbedder();
        ISemdisScopedCache cache = NewCache(embedder);
        embedder.OnEmbed = async token => await cache.InvalidateScopeAsync(token);

        CacheSeedResult result = await cache.SetManyAsync([new CacheSeed("one", new CachedResponse("old")), new CacheSeed("two", new CachedResponse("old"))], Ct);

        Assert.Equal(0, result.Stored);
        Assert.Equal([StoreStatus.RejectedStaleScope, StoreStatus.RejectedStaleScope], result.Rejected.Select(r => r.Status));
    }

    [Fact]
    public async Task Too_Few_Vectors_Store_Nothing()
    {
        using var generator = new BatchCountingGenerator { Missing = 1 };
        ISemdisScopedCache cache = NewCache(new MeaiEmbedder(generator, new EmbedderIdentity("fake-8d", 8)));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await cache.SetManyAsync([new CacheSeed("one", new CachedResponse("1")), new CacheSeed("two", new CachedResponse("2"))], Ct));

        generator.Missing = 0;
        Assert.False((await cache.GetAsync("one", Ct)).IsHit);
    }

    [Fact]
    public async Task A_Mistake_In_The_Last_Seed_Costs_And_Stores_Nothing()
    {
        var embedder = new CoverageCallbackEmbedder();
        ISemdisScopedCache cache = NewCache(embedder);
        var good = new CacheSeed("one", new CachedResponse("1"));
        CacheSeed[] mistakes =
        [
            null!,
            new([], good.Response),
            new(" ", good.Response),
            new("two", null!),
            good with { Options = new CacheEntryOptions { TimeToLive = TimeSpan.Zero } },
        ];

        foreach (CacheSeed mistake in mistakes)
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(async () => await cache.SetManyAsync([good, mistake], Ct));
        }

        Assert.Equal(0, embedder.Calls);
    }

    /// <summary>Records the size of each batch, and can leave vectors out.</summary>
    private sealed class BatchCountingGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        private readonly FakeEmbeddingGenerator _inner = new();

        public List<int> Batches { get; } = [];

        public int Missing { get; set; }

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            string[] texts = [.. values];
            Batches.Add(texts.Length);
            return _inner.GenerateAsync(texts.SkipLast(Missing), options, cancellationToken);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => _inner.GetService(serviceType, serviceKey);

        public void Dispose() => _inner.Dispose();
    }
}
