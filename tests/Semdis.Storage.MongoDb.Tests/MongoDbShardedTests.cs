using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using MongoDB.Bson;
using MongoDB.Driver;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;

namespace Semdis.Storage.MongoDb.Tests;

/// <summary>A sharded cluster of one shard, with its three processes in one container. It never uses a server of yours.</summary>
public sealed class MongoDbShardedTests(MongoDbFixture server)
{
    private const int Port = 27017;

    // The shard and the config server are replica sets of one member each.
    private const string Start = """
        mkdir -p /tmp/c /tmp/s
        mongod --configsvr --replSet c --port 27019 --dbpath /tmp/c --fork --logpath /tmp/c.log
        mongod --shardsvr --replSet s --port 27018 --dbpath /tmp/s --fork --logpath /tmp/s.log
        mongosh --quiet --port 27019 --eval 'rs.initiate({ _id: "c", configsvr: true, members: [{ _id: 0, host: "localhost:27019" }] })'
        mongosh --quiet --port 27018 --eval 'rs.initiate({ _id: "s", members: [{ _id: 0, host: "localhost:27018" }] })'
        exec mongos --configdb c/localhost:27019 --port 27017 --bind_ip_all
        """;

    private static readonly CacheScope s_scope = new()
    {
        TenantId = "tenant",
        AuthorizationScope = "all",
        KnowledgeRevision = "1",
        RequestContext = "chat",
        EmbeddingModel = "model",
        EmbeddingDimensions = 2,
    };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // Each shard has an _id index of its own, so a collection with another shard key can hold one record twice.
    [Fact]
    public async Task ShardedCollectionIsRefusedAndAnUnshardedOneWorks()
    {
        Assert.SkipWhen(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(MongoDbFixture.ConnectionVariable)), "This test needs a cluster of its own.");
        _ = server.ConnectionString;
        await using IContainer container = new ContainerBuilder(MongoDbFixture.Image)
            .WithEntrypoint("bash", "-c", Start)
            .WithPortBinding(Port, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("mongosh", "--quiet", "--eval", "sh.addShard('s/localhost:27018')"))
            .Build();
        await container.StartAsync(Token);
        using var client = new MongoClient($"mongodb://{container.Hostname}:{container.GetMappedPublicPort(Port)}");
        IMongoDatabase database = client.GetDatabase("semdis");
        await client.GetDatabase("admin").RunCommandAsync<BsonDocument>(
            new BsonDocument { { "shardCollection", "semdis.semdis_records_sharded" }, { "key", new BsonDocument("v", 1) } }, cancellationToken: Token);

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await Create(database, "sharded").GetScopeVersionAsync(s_scope, Token));
        Assert.Contains("semdis_records_sharded", refused.Message, StringComparison.Ordinal);

        ISemdisStore store = Create(database, "plain");
        await store.StoreAsync(s_scope, "question", new CachedResponse("answer"), new[] { 1f, 0f }, cancellationToken: Token);
        Assert.True((await store.FindSimilarAsync(s_scope, new[] { 1f, 0f }, cancellationToken: Token)).IsHit);
        Assert.Equal(1, await store.RemoveScopeAsync(s_scope, Token));
        Assert.False((await store.FindExactAsync(s_scope, "question", Token)).IsHit);
    }

    private static ISemdisStore Create(IMongoDatabase database, string cache) => new MongoDbStoreFactory(database).Create(new StoreCreationContext(
        cache,
        new StoreSettings(0.9f, ExactMatchMode.Normalized, TimeToLive: null, MaxEntries: null, MaxBytes: null, MaxEntryBytes: null),
        new EmbedderIdentity("model", 2),
        Services: null,
        TimeProvider.System));
}
