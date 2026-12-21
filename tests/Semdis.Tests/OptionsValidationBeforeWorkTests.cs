using Semdis.InMemory;

namespace Semdis.Tests;

/// <summary>Invalid entry options fail before the embedder or the caller's factory runs, with the store's own exception.</summary>
public sealed class OptionsValidationBeforeWorkTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> InvalidCases => ["too many tags", "tag too long", "empty tag", "null tag", "padded tag", "zero ttl", "negative ttl", "bad tag and ttl"];

    private static CacheEntryOptions Invalid(string name) => name switch
    {
        "too many tags" => new() { Tags = [.. Enumerable.Range(0, CacheEntryOptions.MaxTags + 1).Select(i => "tag-" + i)] },
        "tag too long" => new() { Tags = [new string('t', CacheEntryOptions.MaxTagLength + 1)] },
        "empty tag" => new() { Tags = ["ok", string.Empty] },
        "null tag" => new() { Tags = [null!] },
        "padded tag" => new() { Tags = [" padded"] },
        "zero ttl" => new() { TimeToLive = TimeSpan.Zero },
        "negative ttl" => new() { TimeToLive = TimeSpan.FromSeconds(-1) },
        "bad tag and ttl" => new() { Tags = ["trailing "], TimeToLive = TimeSpan.FromSeconds(-1) },
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static (SemdisCache Cache, CoverageCallbackEmbedder Embedder) NewCache()
    {
        var embedder = new CoverageCallbackEmbedder();
        return (new SemdisCache("faq", new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f }), embedder), embedder);
    }

    /// <summary>What the store itself throws for these options today.</summary>
    private static ArgumentException StoreException(CacheEntryOptions options)
    {
        var store = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f });
        float[] vector = [1, 0, 0, 0, 0, 0, 0, 0];
        CacheScope scope = CoverageHelpers.Scope.Bind(new EmbedderIdentity("callback-8d", 8));
        return Assert.ThrowsAny<ArgumentException>(() => store.TryStore(scope, "q", new CachedResponse("a"), vector, options));
    }

    private static void AssertSameAsStore(CacheEntryOptions options, Exception actual)
    {
        ArgumentException expected = StoreException(options);
        Assert.Equal(expected.GetType(), actual.GetType());
        Assert.Equal(expected.Message, actual.Message);
    }

    [Theory]
    [MemberData(nameof(InvalidCases))]
    public async Task GetOrCreateAsync_With_Invalid_Options_Throws_Before_Embedding_Or_Calling_The_Factory(string name)
    {
        (SemdisCache cache, CoverageCallbackEmbedder embedder) = NewCache();
        CacheEntryOptions options = Invalid(name);
        int factoryCalls = 0;

        Exception thrown = await Assert.ThrowsAnyAsync<ArgumentException>(async () => await cache.ForScope(CoverageHelpers.Scope).GetOrCreateAsync(
            "how do I return an item",
            0,
            (_, _) =>
            {
                factoryCalls++;
                return new ValueTask<CachedResponse>(new CachedResponse("paid answer"));
            },
            options,
            Ct));

        Assert.Equal(0, factoryCalls);
        Assert.Equal(0, embedder.Calls);
        AssertSameAsStore(options, thrown);
    }

    [Theory]
    [MemberData(nameof(InvalidCases))]
    public async Task SetAsync_With_Invalid_Options_Throws_Before_Embedding(string name)
    {
        (SemdisCache cache, CoverageCallbackEmbedder embedder) = NewCache();
        CacheEntryOptions options = Invalid(name);

        Exception thrown = await Assert.ThrowsAnyAsync<ArgumentException>(async () =>
            await cache.ForScope(CoverageHelpers.Scope).SetAsync("how do I return an item", new CachedResponse("a"), options, Ct));

        Assert.Equal(0, embedder.Calls);
        Assert.Equal(0, (await cache.Store.GetStatsAsync(Ct)).EntryCount);
        AssertSameAsStore(options, thrown);
    }

    [Fact]
    public async Task Options_The_Store_Accepts_Still_Pass_Up_Front_Validation()
    {
        (SemdisCache cache, _) = NewCache();
        var options = new CacheEntryOptions
        {
            Tags = [.. Enumerable.Repeat("same", CacheEntryOptions.MaxTags + 4), new string('t', CacheEntryOptions.MaxTagLength)],
            TimeToLive = Timeout.InfiniteTimeSpan,
        };

        CachedResponse response = await cache.ForScope(CoverageHelpers.Scope).GetOrCreateAsync(
            "how do I return an item", 0, (_, _) => new ValueTask<CachedResponse>(new CachedResponse("a")), options, Ct);

        Assert.Equal("a", response.Text);
        Assert.Equal(1, (await cache.Store.GetStatsAsync(Ct)).EntryCount);
    }
}
