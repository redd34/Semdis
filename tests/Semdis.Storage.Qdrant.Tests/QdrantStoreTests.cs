using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Qdrant.Client;
using Qdrant.Client.Grpc;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;

namespace Semdis.Storage.Qdrant.Tests;

/// <summary>What is particular to Qdrant, and so not seen by the conformance kit.</summary>
public class QdrantStoreTests(QdrantFixture server)
{
    private const string Cache = "answers";
    private const int Dimensions = 4;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static CacheScope Scope { get; } = new()
    {
        TenantId = "contoso",
        AuthorizationScope = "public",
        KnowledgeRevision = "1",
        RequestContext = "none",
        EmbeddingModel = "test",
        EmbeddingDimensions = Dimensions,
    };

    [Theory]
    [InlineData("1.15.5")]
    [InlineData("1.9.0")]
    [InlineData("unknown")]
    public async Task AServerThatMayIgnoreTheWriteConditionIsRefused(string version)
    {
        var sent = new List<object>();
        var interceptor = new RewritingInterceptor(reply: request =>
        {
            sent.Add(request);
            return new HealthCheckReply { Version = version };
        });
        using QdrantClient client = RewritingInterceptor.Client(new Uri("http://localhost:1"), interceptor);

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(async () => await VersionAsync(Store(client)));

        Assert.Contains(version, refused.Message, StringComparison.Ordinal);
        Assert.IsType<HealthCheckRequest>(Assert.Single(sent));
    }

    [Theory]
    [InlineData("semdis_", "answers$state")]
    [InlineData("semdis_", "two words")]
    [InlineData("semdis_", "")]
    [InlineData("tenant/", Cache)]
    [InlineData("semdis_", null)]
    public void ANameThatCannotNameACollectionIsRefused(string prefix, string? cache)
    {
        using var client = new QdrantClient(new Uri("http://localhost:1"));
        var options = new QdrantStoreOptions { CollectionPrefix = prefix };

        // Null stands for a name one character too long for the state collection's 255.
        Assert.Throws<ArgumentException>(() => Store(client, options, cache ?? new string('a', 243)));
    }

    [Fact]
    public async Task TheLongestCacheNameIsAccepted()
    {
        server.RequireServer();
        var options = new QdrantStoreOptions { CollectionPrefix = server.NewPrefix() };
        string cache = new('a', 255 - "$state".Length - options.CollectionPrefix.Length);

        Assert.Equal(0, await VersionAsync(Store(server.Client, options, cache)));
    }

    [Fact]
    public async Task WithoutCreateCollectionsTheCollectionsMustExist()
    {
        server.RequireServer();
        string prefix = server.NewPrefix();
        ISemdisStore store = Store(server.Client, new QdrantStoreOptions { CollectionPrefix = prefix, CreateCollections = false });

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await VersionAsync(store));
        Assert.False(await server.Client.CollectionExistsAsync(prefix + Cache, Token));

        await VersionAsync(Store(server.Client, new QdrantStoreOptions { CollectionPrefix = prefix }));
        Assert.Equal(0, await VersionAsync(store));
    }

    [Theory]
    [InlineData(Dimensions + 1, Distance.Dot)]
    [InlineData(Dimensions, Distance.Cosine)]
    public async Task ACollectionWithOtherVectorsIsRefused(int size, Distance distance)
    {
        server.RequireServer();
        string prefix = server.NewPrefix();
        await server.Client.CreateCollectionAsync(prefix + Cache, new VectorParams { Size = (ulong)size, Distance = distance }, cancellationToken: Token);

        ISemdisStore store = Store(server.Client, new QdrantStoreOptions { CollectionPrefix = prefix });

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await VersionAsync(store));
    }

    [Theory]
    [InlineData(false, 256, 200)]
    [InlineData(true, 255, 200)]
    [InlineData(true, 256, 199)]
    public async Task StrictModeTheStoreCannotWorkWithIsRefused(bool exact, uint queryLimit, ulong conditions)
    {
        server.RequireServer();
        string prefix = server.NewPrefix();
        await CreateStrictAsync(prefix, exact, queryLimit, conditions);

        ISemdisStore store = Store(server.Client, new QdrantStoreOptions { CollectionPrefix = prefix });

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await VersionAsync(store));
    }

    // 257 entries are one more than a listing page holds, and more than two of the largest deletes.
    [Fact]
    public async Task TheStrictestAcceptedLimitsServeLookupsAndRemovals()
    {
        server.RequireServer();
        string prefix = server.NewPrefix();
        await CreateStrictAsync(prefix, exact: true, queryLimit: 256, conditions: 200);
        ISemdisStore store = Store(server.Client, new QdrantStoreOptions { CollectionPrefix = prefix });
        for (int i = 0; i < 257; i++)
        {
            await PutAsync(store, "question " + i.ToString(CultureInfo.InvariantCulture), "answer");
        }

        Assert.NotNull((await store.FindSimilarAsync(Scope, Vector(), cancellationToken: Token)).Entry);
        Assert.Equal(257, await store.RemoveByTagAsync(Scope, "tag", Token));
    }

    // Deletes are swallowed, so the invalidated entries stay nearest and the base asks for 512 records.
    [Fact]
    public async Task ALookupPastManyHiddenEntriesStaysWithinTheQueryLimit()
    {
        server.RequireServer();
        string prefix = server.NewPrefix();
        await CreateStrictAsync(prefix, exact: true, queryLimit: 256, conditions: 200);
        var interceptor = new RewritingInterceptor(reply: request => request is DeletePoints
            ? new PointsOperationResponse { Result = new UpdateResult { Status = UpdateStatus.Completed } }
            : null);
        using QdrantClient client = RewritingInterceptor.Client(server.Address, interceptor);
        ISemdisStore store = Store(client, new QdrantStoreOptions { CollectionPrefix = prefix });
        for (int i = 0; i < 65; i++)
        {
            await PutAsync(store, "question " + i.ToString(CultureInfo.InvariantCulture), "hidden");
        }

        await store.RemoveByTagAsync(Scope, "tag", Token);
        await store.StoreAsync(Scope, "visible", new CachedResponse("visible"), new[] { 0.95f, 0.31f, 0f, 0f }, new CacheEntryOptions(), Token);

        CacheLookupResult found = await store.FindSimilarAsync(Scope, Vector(), cancellationToken: Token);

        Assert.Equal("visible", found.Entry?.Response.Text);
    }

    // One node accepts a replication factor of 3, which is enough to see what the store does with the settings.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WritesAreNotAcknowledgedByFewerThanAllReplicas(bool createCollections)
    {
        server.RequireServer();
        string prefix = server.NewPrefix();
        foreach ((string name, ulong size) in new[] { (prefix + Cache, (ulong)Dimensions), (prefix + Cache + "$state", 1UL) })
        {
            await server.Client.CreateCollectionAsync(
                name, new VectorParams { Size = size, Distance = Distance.Dot }, replicationFactor: 3, writeConsistencyFactor: 1, cancellationToken: Token);
        }

        ISemdisStore store = Store(server.Client, new QdrantStoreOptions { CollectionPrefix = prefix, CreateCollections = createCollections, AllowReplication = true });

        if (!createCollections)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await VersionAsync(store));
            return;
        }

        await PutAsync(store, "question", "answer");
        foreach (string name in new[] { prefix + Cache, prefix + Cache + "$state" })
        {
            Assert.Equal(3u, (await server.Client.GetCollectionInfoAsync(name, Token)).Config.Params.WriteConsistencyFactor);
        }
    }

    // Replicas that disagree make Qdrant report a scope state as missing, which reads as "nothing was ever removed".
    [Fact]
    public async Task ReplicatedCollectionsAreRefusedUnlessAllowed()
    {
        server.RequireServer();
        string prefix = server.NewPrefix();
        await server.Client.CreateCollectionAsync(
            prefix + Cache, new VectorParams { Size = Dimensions, Distance = Distance.Dot }, replicationFactor: 2, writeConsistencyFactor: 2, cancellationToken: Token);

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await VersionAsync(Store(server.Client, new QdrantStoreOptions { CollectionPrefix = prefix })));

        Assert.Contains(nameof(QdrantStoreOptions.AllowReplication), refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, await VersionAsync(Store(server.Client, new QdrantStoreOptions { CollectionPrefix = prefix, AllowReplication = true })));
    }

    // Copying a shard to another node by hand leaves the replication factor at 1. One node cannot do it, so the reply is changed.
    [Fact]
    public async Task AShardCopiedByHandIsRefused()
    {
        server.RequireServer();
        var interceptor = new RewritingInterceptor(change: (_, response) =>
        {
            if (response is CollectionClusterInfoResponse shards)
            {
                shards.RemoteShards.Add(new RemoteShardInfo { ShardId = shards.LocalShards[0].ShardId, PeerId = 2 });
            }
        });
        using QdrantClient client = RewritingInterceptor.Client(server.Address, interceptor);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await VersionAsync(Store(client, new QdrantStoreOptions { CollectionPrefix = server.NewPrefix() })));
    }

    // The search returns eight hidden records and not the visible ninth. They are deleted before their content is read.
    [Fact]
    public async Task RecordsDeletedDuringALookupDoNotHideAnotherMatch()
    {
        server.RequireServer();
        var options = new QdrantStoreOptions { CollectionPrefix = server.NewPrefix() };
        ISemdisStore other = Store(server.Client, options);
        var interceptor = new RewritingInterceptor(
            reply: request => request is DeletePoints
                ? new PointsOperationResponse { Result = new UpdateResult { Status = UpdateStatus.Completed } }
                : null,
            change: (request, _) =>
            {
                if (request is QueryPoints { Limit: 8 })
                {
                    other.CompactAsync(Token).AsTask().GetAwaiter().GetResult();
                }
            });
        using QdrantClient client = RewritingInterceptor.Client(server.Address, interceptor);
        ISemdisStore store = Store(client, options);
        for (int i = 0; i < 8; i++)
        {
            await PutAsync(store, "question " + i.ToString(CultureInfo.InvariantCulture), "hidden");
        }

        await store.RemoveByTagAsync(Scope, "tag", Token);
        CacheEntry visible = await store.StoreAsync(Scope, "visible", new CachedResponse("visible"), new[] { 0.95f, 0.31f, 0f, 0f }, new CacheEntryOptions(), Token);

        CacheLookupResult found = await store.FindSimilarAsync(Scope, Vector(), cancellationToken: Token);

        Assert.Equal(visible.Id, found.Entry?.Id);
        Assert.Equal(1, (await store.GetStatsAsync(Token)).EntryCount);
    }

    [Fact]
    public async Task AWriteTheServerDidNotReportAsAppliedIsNotReportedAsStored()
    {
        server.RequireServer();
        var interceptor = new RewritingInterceptor(change: (request, response) =>
        {
            if (request is UpsertPoints)
            {
                ((PointsOperationResponse)response).Result.Status = UpdateStatus.Acknowledged;
            }
        });
        using QdrantClient client = RewritingInterceptor.Client(server.Address, interceptor);
        ISemdisStore store = Store(client, new QdrantStoreOptions { CollectionPrefix = server.NewPrefix() });

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await PutAsync(store, "question", "answer"));
    }

    [Fact]
    public async Task ACallCancelledInFlightThrowsOperationCanceled()
    {
        server.RequireServer();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var armed = new StrongBox<bool>();
        var interceptor = new RewritingInterceptor(reply: request =>
        {
            if (armed.Value && request is GetPoints)
            {
                cancellation.Cancel();
            }

            return null;
        });
        using QdrantClient client = RewritingInterceptor.Client(server.Address, interceptor);
        ISemdisStore store = Store(client, new QdrantStoreOptions { CollectionPrefix = server.NewPrefix() });
        await VersionAsync(store);
        armed.Value = true;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.FindExactAsync(Scope, "question", cancellation.Token));
    }

    // A gRPC client refuses replies over 4 MB, as sent, unless it is set up to take them; random text hardly compresses. Deletes are
    // swallowed, so the nearest entry is a hidden one and the lookup has to read both.
    [Fact]
    public async Task AnswersThatTogetherExceedFourMegabytesAreFoundAndRemoved()
    {
        server.RequireServer();
        var interceptor = new RewritingInterceptor(reply: request => request is DeletePoints
            ? new PointsOperationResponse { Result = new UpdateResult { Status = UpdateStatus.Completed } }
            : null);
        using QdrantClient client = RewritingInterceptor.Client(server.Address, interceptor);
        ISemdisStore store = Store(client, new QdrantStoreOptions { CollectionPrefix = server.NewPrefix() });
        string answer = Convert.ToBase64String(RandomNumberGenerator.GetBytes(3 * 1024 * 1024 / 4 * 3));
        await PutAsync(store, "hidden", answer);
        Assert.Equal(1, await store.RemoveByTagAsync(Scope, "tag", Token));
        CacheEntry visible = await store.StoreAsync(Scope, "visible", new CachedResponse(answer), new[] { 0.95f, 0.31f, 0f, 0f }, new CacheEntryOptions(), Token);

        CacheLookupResult found = await store.FindSimilarAsync(Scope, Vector(), cancellationToken: Token);

        Assert.Equal(visible.Id, found.Entry?.Id);
        Assert.Equal(1, await store.RemoveScopeAsync(Scope, Token));
    }

    private async Task CreateStrictAsync(string prefix, bool exact, uint queryLimit, ulong conditions)
    {
        var strict = new StrictModeConfig { Enabled = true, SearchAllowExact = exact, MaxQueryLimit = queryLimit, FilterMaxConditions = conditions };
        await server.Client.CreateCollectionAsync(
            prefix + Cache, new VectorParams { Size = Dimensions, Distance = Distance.Dot }, strictModeConfig: strict, cancellationToken: Token);
    }

    private static ISemdisStore Store(QdrantClient client, QdrantStoreOptions? options = null, string cache = Cache)
        => new QdrantStoreFactory(client, options).Create(new StoreCreationContext(
            cache,
            new StoreSettings(0.9f, ExactMatchMode.Normalized, TimeToLive: null, MaxEntries: null, MaxBytes: null, MaxEntryBytes: null),
            new EmbedderIdentity("test", Dimensions),
            Services: null,
            TimeProvider.System));

    private static float[] Vector() => [1f, 0f, 0f, 0f];

    private static ValueTask<long> VersionAsync(ISemdisStore store) => store.GetScopeVersionAsync(Scope, Token);

    private static ValueTask<CacheEntry> PutAsync(ISemdisStore store, string question, string answer)
        => store.StoreAsync(Scope, question, new CachedResponse(answer), Vector(), new CacheEntryOptions { Tags = ["tag"] }, Token);
}
