using Microsoft.Extensions.Time.Testing;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace Semdis.Storage.Redis.Tests;

/// <summary>
/// What needs a server of its own: unsafe settings, replicas, restricted users, the script cache, a full server and a restart. These tests use containers of
/// their own and never a server of yours.
/// </summary>
public sealed class RedisDurabilityTests(RedisDurabilityTests.Server server) : IClassFixture<RedisDurabilityTests.Server>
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

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("appendonly", "no", "yes")]
    [InlineData("appendfsync", "everysec", "always")]
    [InlineData("no-appendfsync-on-rewrite", "yes", "no")]
    [InlineData("maxmemory-policy", "allkeys-lru", "noeviction")]
    public async Task ServerThatCanLoseDataIsRefusedUnlessAllowed(string setting, string unsafeValue, string safeValue)
    {
        IDatabase database = server.Connection.GetDatabase();
        await database.ExecuteAsync("CONFIG", "SET", setting, unsafeValue);
        try
        {
            InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => UseAsync(server.Connection, allowDataLoss: false));
            Assert.Contains(unsafeValue, refused.Message, StringComparison.Ordinal);
            await UseAsync(server.Connection, allowDataLoss: true);
        }
        finally
        {
            await database.ExecuteAsync("CONFIG", "SET", setting, safeValue);
        }

        await UseAsync(server.Connection, allowDataLoss: false);
    }

    // The replica runs in the server's own container.
    [Fact]
    public async Task ServerWithAReplicaIsRefusedUnlessAllowed()
    {
        await server.RunAsync("redis-server", "--port", "6380", "--replicaof", "127.0.0.1 6379", "--dir", "/tmp", "--save", string.Empty, "--daemonize", "yes");
        try
        {
            await WaitForReplicasAsync("1");
            InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => UseAsync(server.Connection, allowDataLoss: false));
            Assert.Contains("connected_slaves", refused.Message, StringComparison.Ordinal);
            await UseAsync(server.Connection, allowDataLoss: true);
        }
        finally
        {
            await server.RunAsync("redis-cli", "-p", "6380", "shutdown", "nosave");
            await WaitForReplicasAsync("0");
        }
    }

    [Fact]
    public async Task EveryOperationWorksAfterTheScriptCacheIsFlushed()
    {
        RedisStore store = Open(server.Connection, "semdis-flush");
        CacheEntry first = await PutAsync(store, "first", 1f, 0f, "tag");

        await server.Connection.GetDatabase().ExecuteAsync("SCRIPT", "FLUSH", "SYNC");

        CacheEntry second = await PutAsync(store, "second", 0f, 1f, "tag");
        Assert.Equal(first.Id, (await store.FindSimilarAsync(s_scope, new[] { 1f, 0f }, cancellationToken: Token)).Entry?.Id);
        Assert.True(await store.RemoveAsync(s_scope, first.Id, Token));
        Assert.Equal(1, await store.RemoveScopeAsync(s_scope, Token));
        Assert.False((await store.FindExactAsync(s_scope, second.Question, Token)).IsHit);
    }

    [Theory]
    [InlineData(false, "+config")]
    [InlineData(true, "-config")]
    public async Task ServerWhoseSettingsCannotBeReadIsRefusedUnlessAllowed(bool allowAdmin, string configRule)
    {
        await using ConnectionMultiplexer limited = await ConnectAsUserAsync("limited", allowAdmin, "~*", "+@all", configRule);

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => UseAsync(limited, allowDataLoss: false));
        Assert.Contains("cannot be read", refused.Message, StringComparison.Ordinal);
        await UseAsync(limited, allowDataLoss: true);
    }

    [Fact]
    public async Task UserWhoMayNotAskForCommandsIsToldWhichOneToAllow()
    {
        await using ConnectionMultiplexer limited = await ConnectAsUserAsync("no-command", allowAdmin: false, "~*", "+@all", "-command");

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => UseAsync(limited, allowDataLoss: true));

        Assert.Contains("COMMAND INFO", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheDocumentedPermissionsAreEnoughForEveryOperation()
    {
        await using ConnectionMultiplexer user = await ConnectAsUserAsync(
            "documented", allowAdmin: true, "~semdis-acl:*", "~{semdis-acl:*", "+@connection", "+command|info", "+eval", "+hget", "+hmget", "+hset", "+del", "+sadd", "+srem",
            "+smembers", "+scard", "+vadd", "+vrem", "+vsim", "+vgetattr", "+config|get", "+info");
        RedisStore store = Open(user, "semdis-acl");

        await PutAsync(store, "question", 1f, 0f, "first");
        CacheEntry replaced = await PutAsync(store, "question", 0f, 1f, "second");
        Assert.True((await store.FindSimilarAsync(s_scope, new[] { 0f, 1f }, cancellationToken: Token)).IsHit);
        Assert.Equal(1, (await store.GetStatsAsync(Token)).EntryCount);
        Assert.Equal(0, await store.CompactAsync(Token));
        Assert.True(await store.RemoveAsync(s_scope, replaced.Id, Token));
        await PutAsync(store, "question", 1f, 0f, "third");
        Assert.Equal(1, await store.RemoveByTagAsync(s_scope, "third", Token));
        Assert.Equal(0, await store.RemoveScopeAsync(s_scope, Token));
    }

    [Fact]
    public async Task FullServerRefusesEntriesButStillInvalidates()
    {
        RedisStore store = Open(server.Connection, "semdis-full");
        CacheEntry tagged = await PutAsync(store, "tagged", 1f, 0f, "tag");
        CacheEntry other = await PutAsync(store, "other", 0f, 1f, "kept");
        IDatabase database = server.Connection.GetDatabase();
        await database.ExecuteAsync("CONFIG", "SET", "maxmemory", "1");
        try
        {
            await Assert.ThrowsAsync<RedisServerException>(() => PutAsync(store, "new", 1f, 0f, "tag").AsTask());
            await Assert.ThrowsAsync<RedisServerException>(() => PutAsync(store, "tagged", 0f, 1f, "replacement").AsTask());
            Assert.Equal(tagged.Id, (await store.FindExactAsync(s_scope, "tagged", Token)).Entry?.Id);
            Assert.Equal(2, (await store.GetStatsAsync(Token)).EntryCount);

            Assert.Equal(1, await store.RemoveByTagAsync(s_scope, "tag", Token));
            Assert.False((await store.FindExactAsync(s_scope, "tagged", Token)).IsHit);
            Assert.True(await store.RemoveAsync(s_scope, other.Id, Token));
            Assert.False((await store.FindExactAsync(s_scope, "other", Token)).IsHit);
            Assert.Equal(0, await store.RemoveScopeAsync(s_scope, Token));
        }
        finally
        {
            await database.ExecuteAsync("CONFIG", "SET", "maxmemory", "0");
        }
    }

    // Redis does not persist a VADD on an element that exists, so a replaced vector must be removed first. The search filters on the
    // expiry kept with the vector: a stale one would hide the new answer.
    [Fact]
    public async Task ReplacedEntryIsStillFoundAfterARestart()
    {
        // Skips here when these tests cannot use containers.
        _ = server.Connection;
        await using RedisContainer container = RedisFixture.NewDurableContainer();
        await container.StartAsync(Token);
        var clock = new FakeTimeProvider();
        await using (ConnectionMultiplexer before = await RedisFixture.ConnectAsync(container.GetConnectionString()))
        {
            RedisStore store = Open(before, "semdis-restart", clock);
            await PutAsync(store, "question", 1f, 0f, "first", TimeSpan.FromMinutes(1));
            clock.Advance(TimeSpan.FromHours(1));
            await PutAsync(store, "question", 0f, 1f, "second");
        }

        await container.StopAsync(Token);
        await container.StartAsync(Token);

        await using ConnectionMultiplexer after = await RedisFixture.ConnectAsync(container.GetConnectionString());
        CacheLookupResult found = await Open(after, "semdis-restart", clock).FindSimilarAsync(s_scope, new[] { 0f, 1f }, cancellationToken: Token);

        Assert.True(found.IsHit);
    }

    private static RedisStore Open(IConnectionMultiplexer connection, string prefix, TimeProvider? clock = null)
        => new(connection, Context() with { TimeProvider = clock ?? TimeProvider.System }, new RedisStoreOptions { KeyPrefix = prefix });

    private static StoreCreationContext Context() => new(
        "durability",
        new StoreSettings(0.9f, default(ExactMatchMode), TimeToLive: null, MaxEntries: null, MaxBytes: null, MaxEntryBytes: null),
        new EmbedderIdentity("test-model", 2),
        Services: null,
        TimeProvider.System);

    private static ValueTask<CacheEntry> PutAsync(RedisStore store, string question, float x, float y, string tag, TimeSpan? timeToLive = null)
        => store.StoreAsync(s_scope, question, new CachedResponse("answer"), new[] { x, y }, new CacheEntryOptions { Tags = [tag], TimeToLive = timeToLive }, Token);

    private async Task<ConnectionMultiplexer> ConnectAsUserAsync(string user, bool allowAdmin, params string[] rules)
    {
        object[] arguments = ["SETUSER", user, "reset", "on", ">secret", .. rules];
        await server.Connection.GetDatabase().ExecuteAsync("ACL", arguments);
        ConfigurationOptions options = ConfigurationOptions.Parse(server.ConnectionString);
        options.User = user;
        options.Password = "secret";
        options.AllowAdmin = allowAdmin;
        return await ConnectionMultiplexer.ConnectAsync(options);
    }

    private async Task WaitForReplicasAsync(string count)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
        patience.CancelAfter(TimeSpan.FromSeconds(30));
        while (!((string?)await server.Connection.GetDatabase().ExecuteAsync("INFO", "replication"))!.Contains("connected_slaves:" + count, StringComparison.Ordinal))
        {
            await Task.Delay(50, patience.Token);
        }
    }

    // The first operation that needs the database checks the server.
    private static async Task UseAsync(IConnectionMultiplexer connection, bool allowDataLoss)
    {
        var store = new RedisStore(connection, Context(), new RedisStoreOptions { AllowDataLoss = allowDataLoss });
        await store.GetScopeVersionAsync(s_scope, Token);
    }

    public sealed class Server : IAsyncLifetime
    {
        private RedisContainer? _container;
        private ConnectionMultiplexer? _connection;
        private string? _skipReason = "These tests change server settings, so they do not run with " + RedisFixture.ConnectionVariable + ".";

        public IConnectionMultiplexer Connection
        {
            get
            {
                Assert.SkipWhen(_connection is null, _skipReason ?? string.Empty);
                return _connection;
            }
        }

        // Runs a command in the container of the server.
        public async Task RunAsync(params string[] command)
        {
            _ = Connection;
            await _container!.ExecAsync(command, TestContext.Current.CancellationToken);
        }

        public string ConnectionString => _container?.GetConnectionString() ?? string.Empty;

        public async ValueTask InitializeAsync()
        {
            if (RedisFixture.OwnServer)
            {
                return;
            }

            try
            {
                _container = RedisFixture.NewDurableContainer();
                await _container.StartAsync(TestContext.Current.CancellationToken);
                _connection = await RedisFixture.ConnectAsync(_container.GetConnectionString());
            }
            catch (Exception exception) when (!string.Equals(Environment.GetEnvironmentVariable(RedisFixture.RequireDockerVariable), "true", StringComparison.OrdinalIgnoreCase))
            {
                _skipReason = "Docker with Linux containers is not available: " + exception.GetType().Name + ": " + exception.Message.Split('\n')[0].Trim();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_connection is not null)
            {
                await _connection.DisposeAsync();
            }

            if (_container is not null)
            {
                await _container.DisposeAsync();
            }
        }
    }
}
