using System.Text.RegularExpressions;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;

namespace Semdis.Storage.DynamoDb.Tests;

/// <summary>
/// What the conformance kit cannot see: the item limit, pages of 1 MB, unusual cache names, writes the SDK sends twice and the table
/// checks.
/// </summary>
public sealed class DynamoDbStoreTests(DynamoDbFixture database)
{
    private const int ItemLimit = 400 * 1024;
    private const string Question = "How do I return an item?";

    private static readonly StoreSettings s_settings = new(0.9f, ExactMatchMode.Normalized, TimeToLive: null, MaxEntries: null, MaxBytes: null, MaxEntryBytes: null) { KeepSources = true };
    private static readonly float[] s_vector = [1f, 0f];
    private static readonly CacheScope s_scope = new()
    {
        TenantId = "contoso",
        AuthorizationScope = "public",
        KnowledgeRevision = "1",
        RequestContext = "support",
        EmbeddingModel = "test",
        EmbeddingDimensions = 2,
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnEntryOverTheItemLimitIsRejectedAndTheOldOneStays()
    {
        ISemdisStore store = Create(database.SharedTable, NewCacheName());

        const int passage = 100 * 1024;
        static CachedResponse Response(int length) => new(new string('a', length), [new CachedSource("a") { Passage = new string('p', passage) }]);

        // The longest answer the store accepts beside a long source, found by halving: the server has to take everything the store lets through.
        int accepted = 1;
        int rejected = ItemLimit + 1;
        CacheEntry? kept = null;
        while (rejected - accepted > 1)
        {
            int length = (accepted + rejected) / 2;
            StoreResult result = await store.TryStoreAsync(s_scope, Question, Response(length), s_vector, cancellationToken: Ct);
            if (result.Status == StoreStatus.RejectedTooLarge)
            {
                rejected = length;
            }
            else
            {
                (accepted, kept) = (length, result.Entry);
            }
        }

        Assert.InRange(accepted + passage, ItemLimit - 1024, ItemLimit);
        await Assert.ThrowsAsync<CacheEntryTooLargeException>(
            async () => await store.StoreAsync(s_scope, Question, Response(rejected), s_vector, cancellationToken: Ct));
        Assert.Equal(kept!.Id, (await store.FindExactAsync(s_scope, Question, Ct)).Entry?.Id);
    }

    [Fact]
    public async Task EntriesPastOnePageAreAllFoundCountedAndRemoved()
    {
        ISemdisStore store = Create(database.SharedTable, NewCacheName());
        var answer = new CachedResponse(new string('a', 300 * 1024));
        var ids = new List<Guid>();
        for (int i = 0; i < 8; i++)
        {
            // Every entry but the last is away from the query, so the match is on the last page of its scope.
            CacheEntry entry = await store.StoreAsync(s_scope, "question " + i, answer, i < 7 ? [0f, 1f] : s_vector, cancellationToken: Ct);
            ids.Add(entry.Id);
        }

        Assert.Equal(8, (await store.GetStatsAsync(Ct)).EntryCount);
        Assert.Equal(0, await store.CompactAsync(Ct));
        Assert.Equal(ids[7], (await store.FindSimilarAsync(s_scope, s_vector, cancellationToken: Ct)).Entry?.Id);
        Assert.True(await store.RemoveAsync(s_scope, ids[7], Ct));
        Assert.Equal(7, await store.RemoveScopeAsync(s_scope, Ct));
        Assert.Equal(0, (await store.GetStatsAsync(Ct)).EntryCount);
    }

    // Names that would meet if they were put into the key as they are, or encoded as UTF-8. They are written escaped, because a lone
    // surrogate does not survive as an attribute argument.
    [Theory]
    [InlineData("orders", "orders|")]
    [InlineData("orders", "Orders")]
    [InlineData("a", "a|sha256:")]
    [InlineData(@"lone\ud800", @"lone\udc00")]
    [InlineData("long", null)]
    public async Task UnusualCacheNamesShareNothing(string first, string? second)
    {
        string run = NewCacheName();
        ISemdisStore one = Create(database.SharedTable, run + Regex.Unescape(first));

        // The partition key of DynamoDB holds 2,048 bytes; a cache name can be longer.
        ISemdisStore other = Create(database.SharedTable, run + (second is null ? new string('n', 5000) : Regex.Unescape(second)));
        CacheEntry entry = await one.StoreAsync(s_scope, Question, new CachedResponse("one"), s_vector, cancellationToken: Ct);

        Assert.False((await other.FindExactAsync(s_scope, Question, Ct)).IsHit);
        Assert.False((await other.FindSimilarAsync(s_scope, s_vector, cancellationToken: Ct)).IsHit);
        Assert.Equal(0, (await other.GetStatsAsync(Ct)).EntryCount);
        Assert.Equal(0, await other.RemoveScopeAsync(s_scope, Ct));
        Assert.Equal(entry.Id, (await one.FindExactAsync(s_scope, Question, Ct)).Entry?.Id);
        Assert.Equal(0, await one.GetScopeVersionAsync(s_scope, Ct));
    }

    // The SDK sends a write again when its reply is lost, also when DynamoDB had applied it.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AWriteSentTwiceNeverReplacesANewerOne(bool keyTaken, bool writtenBetween)
    {
        database.RequireDatabase();
        string cache = NewCacheName();
        ISemdisStore other = Create(database.SharedTable, cache);
        if (keyTaken)
        {
            await other.StoreAsync(s_scope, Question, new CachedResponse("first"), s_vector, cancellationToken: Ct);
        }

        using var client = new ResendingClient(database.ServiceUrl);
        ISemdisStore store = Create(database.SharedTable, cache, client: client);
        CacheEntry? newer = null;
        if (writtenBetween)
        {
            client.BeforeResend = async () => newer = await other.StoreAsync(s_scope, Question, new CachedResponse("newer"), s_vector, cancellationToken: Ct);
        }

        StoreResult result = await store.TryStoreAsync(s_scope, Question, new CachedResponse("sent twice"), s_vector, cancellationToken: Ct);

        Assert.Equal(keyTaken ? StoreStatus.Replaced : StoreStatus.Stored, result.Status);
        Assert.Equal((newer ?? result.Entry!).Id, (await other.FindExactAsync(s_scope, Question, Ct)).Entry?.Id);
    }

    [Fact]
    public async Task AMissingTableIsNotCreatedWhenTurnedOff()
    {
        database.RequireDatabase();
        string table = database.NewTable();
        ISemdisStore store = Create(table, "orders", createTable: false);

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.GetScopeVersionAsync(s_scope, Ct));

        Assert.Contains(table, failure.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => database.Client.DescribeTableAsync(table, Ct));
    }

    [Fact]
    public async Task ATableWithoutASortKeyIsRefused()
    {
        database.RequireDatabase();
        string table = database.NewTable();
        await database.Client.CreateTableAsync(
            new CreateTableRequest
            {
                TableName = table,
                AttributeDefinitions = [new AttributeDefinition("pk", ScalarAttributeType.S)],
                KeySchema = [new KeySchemaElement("pk", KeyType.HASH)],
                BillingMode = BillingMode.PAY_PER_REQUEST,
            },
            Ct);
        ISemdisStore store = Create(table, "orders");

        // With one item per scope, a record would replace the scope state and bring removed answers back.
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.GetScopeVersionAsync(s_scope, Ct));
    }

    [Fact]
    public async Task ATableWithKeysThatAreNotStringsIsRefused()
    {
        database.RequireDatabase();
        string table = database.NewTable();
        await database.Client.CreateTableAsync(
            new CreateTableRequest
            {
                TableName = table,
                AttributeDefinitions = [new AttributeDefinition("pk", ScalarAttributeType.N), new AttributeDefinition("sk", ScalarAttributeType.B)],
                KeySchema = [new KeySchemaElement("pk", KeyType.HASH), new KeySchemaElement("sk", KeyType.RANGE)],
                BillingMode = BillingMode.PAY_PER_REQUEST,
            },
            Ct);
        ISemdisStore store = Create(table, "orders");

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.GetScopeVersionAsync(s_scope, Ct));
    }

    // DynamoDB local has no global tables, so the client adds the replica to what it says about the table.
    [Theory]
    [InlineData(null, false, false)]
    [InlineData("EVENTUAL", false, false)]
    [InlineData("EVENTUAL", true, true)]
    [InlineData("STRONG", false, true)]
    public async Task AGlobalTableIsUsedOnlyWithStrongConsistencyOrWhenAllowed(string? consistency, bool allowed, bool used)
    {
        database.RequireDatabase();
        using var client = new ReplicaClient(database.ServiceUrl, consistency);
        var options = new DynamoDbStoreOptions { TableName = database.SharedTable, AllowEventuallyConsistentReplicas = allowed };
        ISemdisStore store = Create(options, NewCacheName(), client);

        Exception? failure = await Record.ExceptionAsync(async () => await store.GetScopeVersionAsync(s_scope, Ct));

        Assert.Equal(used ? null : typeof(InvalidOperationException), failure?.GetType());
    }

    private static string NewCacheName() => "t" + Guid.NewGuid().ToString("N");

    private ISemdisStore Create(string table, string cache, bool createTable = true, IAmazonDynamoDB? client = null)
        => Create(new DynamoDbStoreOptions { TableName = table, CreateTable = createTable }, cache, client);

    private ISemdisStore Create(DynamoDbStoreOptions options, string cache, IAmazonDynamoDB? client)
    {
        database.RequireDatabase();
        var factory = new DynamoDbStoreFactory(client ?? database.Client, options);
        return factory.Create(new StoreCreationContext(cache, s_settings, new EmbedderIdentity("test", 2), Services: null, TimeProvider.System));
    }

    // Does what the SDK does after a lost reply: the applied write goes out again and only the second answer comes back.
    private sealed class ResendingClient(string url) : AmazonDynamoDBClient(DynamoDbFixture.Credentials(), DynamoDbFixture.Config(url))
    {
        private bool _sentTwice;

        public Func<Task>? BeforeResend { get; set; }

        public override async Task<PutItemResponse> PutItemAsync(PutItemRequest request, CancellationToken cancellationToken = default)
        {
            PutItemResponse response = await base.PutItemAsync(request, cancellationToken);
            if (_sentTwice)
            {
                return response;
            }

            _sentTwice = true;
            if (BeforeResend is { } between)
            {
                await between();
            }

            return await base.PutItemAsync(request, cancellationToken);
        }
    }

    private sealed class ReplicaClient(string url, string? consistency) : AmazonDynamoDBClient(DynamoDbFixture.Credentials(), DynamoDbFixture.Config(url))
    {
        public override async Task<DescribeTableResponse> DescribeTableAsync(DescribeTableRequest request, CancellationToken cancellationToken = default)
        {
            DescribeTableResponse response = await base.DescribeTableAsync(request, cancellationToken);
            response.Table.Replicas = [new ReplicaDescription { RegionName = "eu-west-1" }];
            response.Table.MultiRegionConsistency = consistency is null ? null : MultiRegionConsistency.FindValue(consistency);
            return response;
        }
    }
}
