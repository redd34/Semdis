using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Azure.Cosmos;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Testing.Conformance;

namespace Semdis.Storage.CosmosDb.Tests;

public sealed class CosmosDbConformanceTests(CosmosDbFixture database) : SemdisStoreConformanceTests
{
    protected override bool SharesDataBetweenStores => true;

    protected override bool FindsSeveralCandidates => true;

    public override ISemdisStoreFactory CreateFactory()
    {
        database.RequireDatabase();
        return new CosmosDbStoreFactory(database.Client, new CosmosDbStoreOptions { DatabaseId = database.DatabaseId });
    }

    protected override string CacheNameFor(int storeNumber) => "c" + Guid.NewGuid().ToString("N");
}

/// <summary>What the conformance kit cannot see: the account and container checks.</summary>
public sealed class CosmosDbStoreTests(CosmosDbFixture database)
{
    // The emulator reports strong consistency and one region, so the other accounts are checked on the guard itself.
    [Theory]
    [InlineData(ConsistencyLevel.Strong, null, null, 1, 3, false, true)]
    [InlineData(ConsistencyLevel.BoundedStaleness, null, null, 1, 1, false, true)]
    [InlineData(ConsistencyLevel.BoundedStaleness, null, null, 1, 2, false, false)]
    [InlineData(ConsistencyLevel.Session, null, null, 1, 1, false, false)]
    [InlineData(ConsistencyLevel.ConsistentPrefix, null, null, 1, 1, false, false)]
    [InlineData(ConsistencyLevel.Eventual, null, null, 1, 1, false, false)]
    [InlineData(ConsistencyLevel.Session, ConsistencyLevel.Strong, null, 1, 1, false, false)]
    [InlineData(ConsistencyLevel.Strong, ConsistencyLevel.Session, null, 1, 1, false, false)]
    [InlineData(ConsistencyLevel.Strong, ConsistencyLevel.BoundedStaleness, null, 1, 1, false, true)]
    [InlineData(ConsistencyLevel.Strong, ConsistencyLevel.BoundedStaleness, null, 1, 2, false, false)]
    [InlineData(ConsistencyLevel.Strong, null, ReadConsistencyStrategy.Eventual, 1, 1, false, false)]
    [InlineData(ConsistencyLevel.Strong, null, ReadConsistencyStrategy.Session, 1, 1, false, false)]
    [InlineData(ConsistencyLevel.Strong, ConsistencyLevel.Eventual, ReadConsistencyStrategy.GlobalStrong, 1, 2, false, true)]
    [InlineData(ConsistencyLevel.Strong, null, ReadConsistencyStrategy.LatestCommitted, 1, 2, false, false)]
    [InlineData(ConsistencyLevel.Strong, null, ReadConsistencyStrategy.LatestCommitted, 1, 1, false, true)]
    [InlineData(ConsistencyLevel.Session, null, ReadConsistencyStrategy.LatestCommitted, 1, 1, false, false)]
    [InlineData(ConsistencyLevel.Eventual, ConsistencyLevel.Eventual, null, 1, 3, true, true)]
    [InlineData(ConsistencyLevel.Session, null, null, 2, 2, true, false)]
    [InlineData(ConsistencyLevel.BoundedStaleness, null, null, 2, 2, false, false)]
    public void OnlyReadsThatSeeEveryWriteAreAccepted(
        ConsistencyLevel account, ConsistencyLevel? client, ReadConsistencyStrategy? strategy, int writeRegions, int readRegions, bool allowWeak, bool accepted)
    {
        Exception? exception = Record.Exception(() => RequireConsistency(null, account, client, strategy, writeRegions, readRegions, allowWeak));

        Assert.Equal(accepted, exception is null);
        Assert.True(exception is null or InvalidOperationException);
    }

    // Built in code: an attribute argument cannot hold an unpaired surrogate.
    public static TheoryData<string, string, int> Unusable => new()
    {
        { "semdis", "a/b", 8 },
        { "semdis", "trailing ", 8 },
        { "data?base", "cache", 8 },
        { "semdis", "a%20b", 8 },
        { "data%41", "cache", 8 },
        { "semdis", "a" + '\uD800', 8 },
        { "semdis", "cache", 4097 },
    };

    [Theory]
    [MemberData(nameof(Unusable), DisableDiscoveryEnumeration = true)]
    public void UnusableNamesAndDimensionsAreRefused(string databaseId, string cacheName, int dimensions)
    {
        using var client = new CosmosClient("https://localhost:1/", Convert.ToBase64String(new byte[64]));
        var options = new CosmosDbStoreOptions { DatabaseId = databaseId };

        Assert.ThrowsAny<ArgumentException>(() => new CosmosDbStore(client, Context(cacheName, dimensions), options));
    }

    // The check runs on the real account: the client's own level is what a user most easily gets wrong.
    [Fact]
    public async Task AClientThatWeakensConsistencyIsRefusedUnlessAllowed()
    {
        database.RequireDatabase();
        using CosmosClient client = database.NewClient(ConsistencyLevel.Session);
        StoreCreationContext context = Context(NewName(), 8);
        var strict = new CosmosDbStore(client, context, new CosmosDbStoreOptions { DatabaseId = database.DatabaseId });
        var lenient = new CosmosDbStore(client, context, new CosmosDbStoreOptions { DatabaseId = database.DatabaseId, AllowWeakConsistency = true });

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await strict.GetStatsAsync(Token));
        Assert.Equal(0, (await lenient.GetStatsAsync(Token)).EntryCount);
    }

    // The emulator does not report a container's vector policy, so the policy cases are checked on the guard itself.
    [Theory]
    [InlineData("/pk", null, IndexingMode.Consistent, 8, DistanceFunction.Cosine, true)]
    [InlineData("/pk", -1, IndexingMode.Consistent, null, DistanceFunction.Cosine, true)]
    [InlineData("/other", null, IndexingMode.Consistent, 8, DistanceFunction.Cosine, false)]
    [InlineData("/pk", 3600, IndexingMode.Consistent, 8, DistanceFunction.Cosine, false)]
    [InlineData("/pk", null, IndexingMode.None, 8, DistanceFunction.Cosine, false)]
    [InlineData("/pk", null, IndexingMode.Consistent, 4, DistanceFunction.Cosine, false)]
    [InlineData("/pk", null, IndexingMode.Consistent, 8, DistanceFunction.DotProduct, false)]
    public void OnlyAContainerThatCanHoldTheCacheIsAccepted(
        string partitionKeyPath, int? timeToLive, IndexingMode indexing, int? dimensions, DistanceFunction distance, bool accepted)
    {
        var properties = new ContainerProperties("container", partitionKeyPath) { DefaultTimeToLive = timeToLive };
        properties.IndexingPolicy.IndexingMode = indexing;
        if (dimensions is { } size)
        {
            properties.VectorEmbeddingPolicy = new([new() { Path = "/embedding", DataType = VectorDataType.Float32, DistanceFunction = distance, Dimensions = size }]);
        }

        Exception? exception = Record.Exception(() => RequireContainer(null, properties, 8));

        Assert.Equal(accepted, exception is null);
        Assert.True(exception is null or InvalidOperationException);
    }

    // A time to live would expire scope states, so the store must see it on a container that is already there.
    [Fact]
    public async Task AnExistingContainerWithATimeToLiveIsRefused()
    {
        database.RequireDatabase();
        string name = NewName();
        Database created = (await database.Client.CreateDatabaseIfNotExistsAsync(database.DatabaseId, cancellationToken: Token)).Database;
        await created.CreateContainerAsync(new ContainerProperties("semdis_" + name, "/pk") { DefaultTimeToLive = 3600 }, cancellationToken: Token);
        var store = new CosmosDbStore(database.Client, Context(name, 8), new CosmosDbStoreOptions { DatabaseId = database.DatabaseId });

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.GetStatsAsync(Token));
    }

    [Fact]
    public async Task AnEntryOverTheItemLimitIsRejectedAndKeepsTheOldOne()
    {
        database.RequireDatabase();
        var store = new CosmosDbStore(database.Client, Context(NewName(), 8), new CosmosDbStoreOptions { DatabaseId = database.DatabaseId });
        CacheScope scope = Scope();
        float[] vector = [1, 0, 0, 0, 0, 0, 0, 0];
        CacheEntry old = await store.StoreAsync(scope, "question", new CachedResponse("answer"), vector, cancellationToken: Token);

        // Each part alone would fit.
        var tooLarge = new CachedResponse(new string('x', 1_100_000), [new CachedSource("a") { Passage = new string('p', 1_100_000) }]);
        StoreResult result = await store.TryStoreAsync(scope, "question", tooLarge, vector, cancellationToken: Token);

        Assert.Equal(StoreStatus.RejectedTooLarge, result.Status);
        Assert.Equal(old.Id, (await store.FindExactAsync(scope, "question", Token)).Entry?.Id);
    }

    [Fact]
    public async Task AMissingContainerIsReportedWhenItMustNotBeCreated()
    {
        database.RequireDatabase();
        var options = new CosmosDbStoreOptions { DatabaseId = database.DatabaseId, CreateIfNotExists = false };
        var store = new CosmosDbStore(database.Client, Context(NewName(), 8), options);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.GetStatsAsync(Token));

        Assert.Contains(nameof(CosmosDbStoreOptions.CreateIfNotExists), exception.Message, StringComparison.Ordinal);
    }

    // Far more writers than a read-then-replace loop can let through one at a time.
    [Fact]
    public async Task ManyWritesOfOneQuestionAtOnceAllSucceed()
    {
        database.RequireDatabase();
        var store = new CosmosDbStore(database.Client, Context(NewName(), 8), new CosmosDbStoreOptions { DatabaseId = database.DatabaseId });
        CacheScope scope = Scope();
        float[] vector = [1, 0, 0, 0, 0, 0, 0, 0];

        CacheEntry[] written = await Task.WhenAll(Enumerable.Range(0, 300)
            .Select(_ => store.StoreAsync(scope, "question", new CachedResponse("answer"), vector, cancellationToken: Token).AsTask()));

        Assert.Contains((await store.FindExactAsync(scope, "question", Token)).Entry!.Id, written.Select(entry => entry.Id));
    }

    // The kit compares values, and -0 equals 0; the contract says bit for bit.
    [Fact]
    public async Task ANegativeZeroInAnEmbeddingKeepsItsSign()
    {
        database.RequireDatabase();
        var store = new CosmosDbStore(database.Client, Context(NewName(), 8), new CosmosDbStoreOptions { DatabaseId = database.DatabaseId });
        float[] vector = [1, -0f, 0, 0, 0, 0, 0, 0];
        await store.StoreAsync(Scope(), "question", new CachedResponse("answer"), vector, cancellationToken: Token);

        List<StoreRecord> records = [];
        await foreach (StoreRecord record in ListRecords(store, null, withContent: true, Token))
        {
            records.Add(record);
        }

        Assert.Equal(vector.Select(BitConverter.SingleToInt32Bits), Assert.Single(records).Embedding.ToArray().Select(BitConverter.SingleToInt32Bits));
    }

    // The client's serializer is the user's: nothing the store writes or queries may depend on it.
    [Fact]
    public async Task ASerializerThatWritesNumbersAsStringsChangesNothing()
    {
        database.RequireDatabase();
        using CosmosClient client = database.NewClient(serializer: new JsonSerializerOptions { NumberHandling = JsonNumberHandling.WriteAsString });
        var store = new CosmosDbStore(client, Context(NewName(), 8), new CosmosDbStoreOptions { DatabaseId = database.DatabaseId });
        CacheScope scope = Scope();
        float[] vector = [1, 0, 0, 0, 0, 0, 0, 0];

        // The second invalidation changes a state that is there.
        await store.RemoveScopeAsync(scope, Token);
        await store.RemoveScopeAsync(scope, Token);
        CacheEntry entry = await store.StoreAsync(scope, "question", new CachedResponse("answer"), vector, cancellationToken: Token);

        Assert.Equal(2, await store.GetScopeVersionAsync(scope, Token));
        Assert.Equal(entry.Id, (await store.FindSimilarAsync(scope, vector, cancellationToken: Token)).Entry?.Id);
    }

    private static CacheScope Scope() => new()
    {
        TenantId = "tenant",
        AuthorizationScope = "public",
        KnowledgeRevision = "1",
        RequestContext = "none",
        EmbeddingModel = "test-model",
        EmbeddingDimensions = 8,
    };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string NewName() => "c" + Guid.NewGuid().ToString("N");

    private static StoreCreationContext Context(string cacheName, int dimensions) => new(
        cacheName,
        new StoreSettings(0.9f, ExactMatchMode.Normalized, TimeToLive: null, MaxEntries: null, MaxBytes: null, MaxEntryBytes: null) { KeepSources = true },
        new EmbedderIdentity("test-model", dimensions),
        Services: null,
        TimeProvider.System);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ListRecordsAsync")]
    private static extern IAsyncEnumerable<StoreRecord> ListRecords(CosmosDbStore store, string? scope, bool withContent, CancellationToken cancellationToken);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "RequireContainer")]
    private static extern void RequireContainer(CosmosDbStore? type, ContainerProperties properties, int dimensions);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "RequireConsistency")]
    private static extern void RequireConsistency(
        CosmosDbStore? type, ConsistencyLevel account, ConsistencyLevel? client, ReadConsistencyStrategy? strategy, int writeRegions, int readRegions, bool allowWeakConsistency);
}
