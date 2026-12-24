using System.Collections.Concurrent;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;

namespace Semdis.Storage.MongoDb.Tests;

/// <summary>What the conformance kit cannot see: MongoDB's duplicate keys, its document limit, its names, settings and concerns.</summary>
public sealed class MongoDbStoreTests(MongoDbFixture server, MongoDbReplicaSetFixture replicaSet)
{
    private const string Question = "How long do refunds take?";
    private static readonly float[] s_vector = [1, 0];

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

    // Writers that insert one new key at once get duplicate keys, also the one with the newest version. Its record must be kept.
    [Fact]
    public async Task RacingUpsertsOfOneKeyKeepTheNewestVersion()
    {
        const int writers = 8;
        var store = new Probe(server.NewDatabase(), Context("race"));
        await store.GetScopeVersionAsync(s_scope, Token);

        for (int round = 0; round < 100; round++)
        {
            string key = "key" + round;
            StoreWriteOutcome[] outcomes = await Task.WhenAll(Enumerable.Range(1, writers).Select(version =>
                Task.Run(async () => await store.WriteAsync(Record(key, version), Token), Token)));

            Assert.Equal(writers, (await store.ReadAsync(s_scope.Fingerprint, key, Token))?.ScopeVersion);
            Assert.NotEqual(StoreWriteOutcome.Superseded, outcomes[^1]);
            Assert.Single(outcomes, StoreWriteOutcome.Inserted);
        }
    }

    [Fact]
    public async Task EntryOverTheDocumentLimitIsRejectedAndChangesNothing()
    {
        var store = new MongoDbStore(server.NewDatabase(), Context("large"));
        CacheEntry old = await store.StoreAsync(s_scope, Question, new CachedResponse("Five days."), s_vector, cancellationToken: Token);
        var tooLarge = new CachedResponse(new string('a', 9 * 1024 * 1024), [new CachedSource("a") { Passage = new string('p', 9 * 1024 * 1024) }]); // each part alone would fit

        StoreResult result = await store.TryStoreAsync(s_scope, Question, tooLarge, s_vector, cancellationToken: Token);

        Assert.Equal(StoreStatus.RejectedTooLarge, result.Status);
        await Assert.ThrowsAsync<CacheEntryTooLargeException>(async () => await store.StoreAsync(s_scope, Question, tooLarge, s_vector, cancellationToken: Token));
        Assert.Equal(old.Id, (await store.FindExactAsync(s_scope, Question, Token)).Entry?.Id);
    }

    // Built in code: an attribute argument cannot hold an unpaired surrogate.
    public static TheoryData<string> BadCacheNames => ["a$b", "a\0b", "a" + '\uD800', new string('a', 300), "a.system.views", ".system.js"];

    [Theory]
    [MemberData(nameof(BadCacheNames), DisableDiscoveryEnumeration = true)]
    public void CacheNameThatCannotNameACollectionIsRefused(string cache)
    {
        // No server is needed: the name is refused before anything is sent.
        using var client = new MongoClient();

        Assert.Throws<ArgumentException>(() => new MongoDbStore(client.GetDatabase("semdis"), Context(cache)));
    }

    [Theory]
    [InlineData("a_state")]
    [InlineData("state_a")]
    public async Task CacheNamesThatLookLikeStateCollectionsStayApart(string other)
    {
        IMongoDatabase database = server.NewDatabase();
        var store = new MongoDbStore(database, Context("a"));
        await store.RemoveScopeAsync(s_scope, Token);

        StoreStats stats = await new MongoDbStore(database, Context(other)).GetStatsAsync(Token);

        Assert.Equal(0, stats.EntryCount);
    }

    // A collection that drops documents, or refuses some, breaks the guarantees: a lost state makes removed answers readable.
    [Theory]
    [InlineData("semdis_state_c", "capped")]
    [InlineData("semdis_records_c", "capped")]
    [InlineData("semdis_state_c", "ttl")]
    [InlineData("semdis_records_c", "unique")]
    public async Task UnsafeCollectionIsRefused(string collection, string setting)
    {
        IMongoDatabase database = server.NewDatabase();
        if (setting == "capped")
        {
            await database.CreateCollectionAsync(collection, new CreateCollectionOptions { Capped = true, MaxSize = 4096 }, Token);
        }
        else
        {
            var options = setting == "ttl"
                ? new CreateIndexOptions { ExpireAfter = TimeSpan.FromHours(1) }
                : new CreateIndexOptions { Unique = true };
            var index = new CreateIndexModel<BsonDocument>(Builders<BsonDocument>.IndexKeys.Ascending("other"), options);
            await database.GetCollection<BsonDocument>(collection).Indexes.CreateOneAsync(index, options: null, Token);
        }

        var store = new MongoDbStore(database, Context("c"));

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.RemoveScopeAsync(s_scope, Token));
        Assert.Contains(collection, refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, await database.GetCollection<BsonDocument>("semdis_state_c").CountDocumentsAsync(Builders<BsonDocument>.Filter.Empty, options: null, Token));
    }

    [Fact]
    public async Task LocalDatabaseIsRefused()
    {
        // No server is needed: it is refused before anything is sent.
        using var client = new MongoClient();
        var store = new MongoDbStore(client.GetDatabase("local"), Context("c"));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.GetScopeVersionAsync(s_scope, Token));
    }

    // A client set to weaker concerns must not weaken the store. With other nodes to overtake the primary, state reads and the
    // listings of removals must also be linearizable, and bounded in time.
    [Theory]
    [InlineData(false, "majority")]
    [InlineData(true, "linearizable")]
    public async Task ReadsAndWritesAreAsStrongAsTheServerAllows(bool replicated, string strongest)
    {
        MongoDbFixture chosen = replicated ? replicaSet : server;
        var commands = new ConcurrentQueue<(string Name, BsonDocument Command)>();
        MongoClientSettings settings = MongoClientSettings.FromConnectionString(chosen.ConnectionString);
        settings.WriteConcern = WriteConcern.W1;
        settings.ReadConcern = ReadConcern.Local;
        settings.ClusterConfigurator = cluster => cluster.Subscribe<CommandStartedEvent>(e => commands.Enqueue((e.CommandName, (BsonDocument)e.Command.DeepClone())));
        using var client = new MongoClient(settings);
        var store = new MongoDbStore(client.GetDatabase(chosen.NewDatabase().DatabaseNamespace.DatabaseName), Context("concerns"));

        CacheEntry entry = await store.StoreAsync(s_scope, Question, new CachedResponse("Five days."), s_vector, cancellationToken: Token);
        await store.FindSimilarAsync(s_scope, s_vector, cancellationToken: Token);
        await store.RemoveAsync(s_scope, entry.Id, Token);

        BsonDocument[] writes = [.. commands.Where(c => c.Name is "insert" or "update" or "delete").Select(c => c.Command)];
        BsonDocument[] reads = [.. commands.Where(c => c.Name == "find").Select(c => c.Command)];
        BsonDocument[] states = [.. reads.Where(c => c["find"] == "semdis_state_concerns")];
        BsonDocument[] listings = [.. reads.Where(c => c["filter"].AsBsonDocument.Contains("s"))];
        BsonDocument[] removals = [.. listings.Where(c => c.Contains("projection"))];
        BsonDocument[] lookups = [.. listings.Where(c => !c.Contains("projection"))];

        Assert.NotEmpty(writes);
        Assert.All(writes, c => Assert.Equal(new BsonDocument { { "w", "majority" }, { "j", true } }, c["writeConcern"]));
        Assert.NotEmpty(states);
        Assert.NotEmpty(removals);
        Assert.All(states.Concat(removals), c =>
        {
            Assert.Equal(strongest, c["readConcern"]["level"]);
            Assert.Equal(replicated, c.Contains("maxTimeMS"));
        });
        Assert.NotEmpty(lookups);
        Assert.All(lookups, c => Assert.Equal("majority", c["readConcern"]["level"]));
    }

    private static StoreCreationContext Context(string cache) => new(
        cache,
        new StoreSettings(0.9f, ExactMatchMode.Normalized, TimeToLive: null, MaxEntries: null, MaxBytes: null, MaxEntryBytes: null) { KeepSources = true },
        new EmbedderIdentity("model", 2),
        Services: null,
        TimeProvider.System);

    private static StoreRecord Record(string key, long version) =>
        new(s_scope.Fingerprint, key, Guid.CreateVersion7(), version, Question, "Five days.", [], s_vector, StoreRecord.NeverExpires);

    // Reaches the guarded upsert, which only races for certain when it is called directly.
    private sealed class Probe(IMongoDatabase database, StoreCreationContext context) : MongoDbStore(database, context)
    {
        public ValueTask<StoreWriteOutcome> WriteAsync(StoreRecord record, CancellationToken cancellationToken) => WriteRecordAsync(record, cancellationToken);

        public ValueTask<StoreRecord?> ReadAsync(string scope, string key, CancellationToken cancellationToken) => ReadRecordAsync(scope, key, cancellationToken);
    }
}
