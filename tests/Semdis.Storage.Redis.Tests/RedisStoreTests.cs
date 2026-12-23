using Microsoft.Extensions.Time.Testing;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using StackExchange.Redis;

namespace Semdis.Storage.Redis.Tests;

/// <summary>What the conformance kit cannot see: the keys the store keeps, the script cache and the exactness of a large search.</summary>
public sealed class RedisStoreTests(RedisFixture redis)
{
    private static readonly CacheScope s_scope = new()
    {
        TenantId = "tenant",
        AuthorizationScope = "public",
        KnowledgeRevision = "1",
        RequestContext = "context",
        EmbeddingModel = "test-model",
        EmbeddingDimensions = 2,
    };

    public static TheoryData<string, string> UnusableNames { get; } = new()
    {
        { string.Empty, "cache" },
        { "a{b", "cache" },
        { "a}b", "cache" },
        { "semdis", "a:b" },
        { "semdis", "a{b" },
        { "semdis", "a}b" },
        { "semdis", new string((char)0xD800, 1) },
    };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EveryOperationWorksAfterTheScriptCacheIsFlushed()
    {
        RedisStore store = Open(redis.NewPrefix(), TimeProvider.System);
        CacheEntry first = await PutAsync(store, "first", 1f, 0f);

        await redis.Connection.GetDatabase().ExecuteAsync("SCRIPT", "FLUSH", "SYNC");

        CacheEntry second = await PutAsync(store, "second", 0f, 1f);
        Assert.Equal(first.Id, (await store.FindSimilarAsync(s_scope, new float[] { 1f, 0f }, cancellationToken: Token)).Entry?.Id);
        Assert.True(await store.RemoveAsync(s_scope, first.Id, Token));
        Assert.Equal(1, await store.RemoveScopeAsync(s_scope, Token));
        Assert.False((await store.FindExactAsync(s_scope, second.Question, Token)).IsHit);
    }

    [Fact]
    public async Task RemovedEntriesLeaveOnlyTheStateAndTheScopeRegistry()
    {
        string prefix = redis.NewPrefix();
        RedisStore store = Open(prefix, TimeProvider.System);
        await PutAsync(store, "first", 1f, 0f);
        await PutAsync(store, "second", 0f, 1f);

        await store.RemoveScopeAsync(s_scope, Token);

        IDatabase database = redis.Connection.GetDatabase();
        var keys = new List<string>();
        foreach (IServer server in redis.Connection.GetServers().Where(server => !server.IsReplica))
        {
            await foreach (RedisKey key in server.KeysAsync(database.Database, "*" + prefix + ":*").WithCancellation(Token))
            {
                keys.Add(key.ToString());
            }
        }

        Assert.Equal(
            ["{" + prefix + ":cache:" + s_scope.Fingerprint + "}:state", prefix + ":cache:scopes"],
            keys.OrderByDescending(key => key.StartsWith('{')));
    }

    // Redis bounds the effort of a filtered search unless it is told to be exact.
    [Fact]
    public async Task ManyCloserExpiredEntriesDoNotHideALiveOne()
    {
        var clock = new FakeTimeProvider();
        RedisStore store = Open(redis.NewPrefix(), clock);
        for (int i = 0; i < 500; i++)
        {
            float angle = i * 0.0005f;
            await PutAsync(store, "expiring " + i, MathF.Cos(angle), MathF.Sin(angle), TimeSpan.FromMinutes(1));
        }

        CacheEntry live = await PutAsync(store, "live", 0.95f, 0.3122499f);
        clock.Advance(TimeSpan.FromHours(1));

        CacheLookupResult found = await store.FindSimilarAsync(s_scope, new float[] { 1f, 0f }, cancellationToken: Token);

        Assert.Equal(live.Id, found.Entry?.Id);
    }

    // Not listed while tests are discovered: an unpaired surrogate does not survive the name of a test case.
    [Theory]
    [MemberData(nameof(UnusableNames), DisableDiscoveryEnumeration = true)]
    public void NamesThatWouldMixKeysAreRefused(string prefix, string cacheName)
    {
        redis.RequireServer();

        Assert.Throws<ArgumentException>(() => new RedisStore(redis.Connection, Context(cacheName, TimeProvider.System), new RedisStoreOptions { KeyPrefix = prefix }));
    }

    [Fact]
    public void MoreDimensionsThanAVectorSetHoldsAreRefused()
    {
        redis.RequireServer();
        StoreCreationContext context = Context("cache", TimeProvider.System);

        _ = new RedisStore(redis.Connection, context with { Embedder = new EmbedderIdentity("test-model", 65536) });
        Assert.Throws<ArgumentException>(() => new RedisStore(redis.Connection, context with { Embedder = new EmbedderIdentity("test-model", 65537) }));
    }

    private static StoreCreationContext Context(string cacheName, TimeProvider clock) => new(
        cacheName,
        new StoreSettings(0.9f, default(ExactMatchMode), TimeToLive: null, MaxEntries: null, MaxBytes: null, MaxEntryBytes: null),
        new EmbedderIdentity("test-model", 2),
        Services: null,
        clock);

    private static ValueTask<CacheEntry> PutAsync(RedisStore store, string question, float x, float y, TimeSpan? timeToLive = null)
        => store.StoreAsync(s_scope, question, new CachedResponse("answer"), new[] { x, y }, new CacheEntryOptions { TimeToLive = timeToLive }, Token);

    private RedisStore Open(string prefix, TimeProvider clock)
    {
        redis.RequireServer();
        return new RedisStore(redis.Connection, Context("cache", clock), new RedisStoreOptions { KeyPrefix = prefix });
    }
}
