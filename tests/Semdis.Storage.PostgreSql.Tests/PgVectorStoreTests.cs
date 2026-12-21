using System.Text;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;

namespace Semdis.Storage.PostgreSql.Tests;

/// <summary>What the conformance kit cannot see: durability, table isolation, schema checks, real concurrency, cancellation and identifiers.</summary>
public sealed class PgVectorStoreTests(PostgresFixture database)
{
    private const int Dimensions = 8;
    private const string Question = "How do I return an item?";

    private static readonly StoreSettings s_settings = new(0.9f, ExactMatchMode.Normalized, TimeToLive: null, MaxEntries: null, MaxBytes: null, MaxEntryBytes: null);
    private static readonly CacheScope s_scope = ScopeFor("contoso");
    private static readonly CachedResponse s_answer = new("Start a return from the Orders page.");

    private readonly FakeTimeProvider _clock = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NewDataSourceAndFactory_SeeTheSameEntriesAndVersions_AndTheVersionNeverGoesBack()
    {
        database.RequireDatabase();
        var options = new PgVectorStoreOptions { Schema = PostgresFixture.NewSchema() };
        ISemdisStore before = Create(new PgVectorStoreFactory(database.DataSource, options));
        CacheEntry entry = await before.StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct);
        await before.RemoveByTagAsync(s_scope, "nothing", Ct);
        await before.RemoveByTagAsync(s_scope, "nothing", Ct);
        long version = await before.GetScopeVersionAsync(s_scope, Ct);

        // A "restart": a new data source (new connections) and a new factory over the same database and schema.
        await using NpgsqlDataSource restarted = NpgsqlDataSource.Create(database.ConnectionString);
        ISemdisStore after = Create(new PgVectorStoreFactory(restarted, options));

        Assert.Equal(entry.Id, (await after.FindExactAsync(s_scope, Question, Ct)).Entry?.Id);
        Assert.Equal(2, version);
        Assert.Equal(version, await after.GetScopeVersionAsync(s_scope, Ct));
        await after.RemoveScopeAsync(s_scope, Ct);
        Assert.Equal(version + 1, await after.GetScopeVersionAsync(s_scope, Ct));
        Assert.False((await after.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct)).IsHit);
    }

    [Fact]
    public async Task TwoCacheNames_DoNotShareRowsOrVersions()
    {
        database.RequireDatabase();
        var factory = new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = PostgresFixture.NewSchema() });
        ISemdisStore orders = Create(factory, "orders");
        ISemdisStore faq = Create(factory, "faq");

        await orders.StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct);
        await orders.RemoveByTagAsync(s_scope, "refunds", Ct);

        Assert.False((await faq.FindExactAsync(s_scope, Question, Ct)).IsHit);
        Assert.False((await faq.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct)).IsHit);
        Assert.Equal(0, await faq.GetScopeVersionAsync(s_scope, Ct));
        Assert.Equal(0, (await faq.GetStatsAsync(Ct)).EntryCount);
        Assert.True((await orders.FindExactAsync(s_scope, Question, Ct)).IsHit);
    }

    [Fact]
    public async Task ExistingTableWithOtherDimensions_FailsClearlyAndIsNotChanged()
    {
        database.RequireDatabase();
        var factory = new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = PostgresFixture.NewSchema() });
        ISemdisStore eight = Create(factory);
        await eight.StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct);
        ISemdisStore sixteen = Create(factory, dimensions: 16);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await sixteen.GetStatsAsync(Ct));

        Assert.Contains("8-dimension", error.Message, StringComparison.Ordinal);
        Assert.Contains("makes 16", error.Message, StringComparison.Ordinal);
        Assert.True((await eight.FindExactAsync(s_scope, Question, Ct)).IsHit);
    }

    [Fact]
    public async Task WithoutCreateSchema_MissingTablesFailClearly_AndTablesMadeElsewhereWork()
    {
        database.RequireDatabase();
        string schema = PostgresFixture.NewSchema();
        ISemdisStore unmanaged = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = schema, CreateSchema = false }));

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await unmanaged.GetScopeVersionAsync(s_scope, Ct));
        Assert.Contains("does not exist", error.Message, StringComparison.Ordinal);

        // Someone else creates the tables (here, a store that may); the unmanaged store then works, because a failed check is not remembered.
        await Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = schema })).GetStatsAsync(Ct);
        await unmanaged.StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct);
        Assert.True((await unmanaged.FindExactAsync(s_scope, Question, Ct)).IsHit);
    }

    [Fact]
    public async Task LateWrites_RacingInvalidationsOnManyConnections_NeverSurvive()
    {
        database.RequireDatabase();
        const int writers = 24;
        ISemdisStore store = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = PostgresFixture.NewSchema() }));
        await store.GetStatsAsync(Ct); // create the tables before the race
        for (int round = 0; round < 30; round++)
        {
            var stale = new CacheEntryOptions { ExpectedScopeVersion = await store.GetScopeVersionAsync(s_scope, Ct), Tags = ["refunds"] };
            bool wholeScope = round % 2 == 0;
            using var start = new SemaphoreSlim(0);
            Task<StoreResult>[] writes = [.. Enumerable.Range(0, writers).Select(writer => Task.Run(
                async () =>
                {
                    await start.WaitAsync(Ct);
                    return await store.TryStoreAsync(s_scope, Question + writer, s_answer, Axis(), stale, Ct);
                },
                Ct))];
            Task<int> invalidation = Task.Run(
                async () =>
                {
                    await start.WaitAsync(Ct);
                    return wholeScope ? await store.RemoveScopeAsync(s_scope, Ct) : await store.RemoveByTagAsync(s_scope, "refunds", Ct);
                },
                Ct);

            start.Release(writers + 1);
            await invalidation;
            StoreResult[] results = await Task.WhenAll(writes);

            // A write that won the lock before the invalidation was deleted by it; every later one was rejected.
            Assert.All(results, result => Assert.True(result.IsStored || result.Status == StoreStatus.RejectedStaleScope));
            Assert.Equal(0, (await store.GetStatsAsync(Ct)).EntryCount);
        }
    }

    [Fact]
    public async Task Cancellation_StopsAnInFlightCommand_AndChangesNothing()
    {
        database.RequireDatabase();
        string schema = PostgresFixture.NewSchema();
        ISemdisStore store = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = schema }));
        await store.StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct);
        await store.RemoveByTagAsync(s_scope, "nothing", Ct);

        // Another session holds the scope's version row, so the invalidation waits on the database until it is cancelled.
        await using NpgsqlConnection holder = await database.DataSource.OpenConnectionAsync(Ct);
        await using NpgsqlTransaction transaction = await holder.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand($"SELECT version FROM \"{schema}\".\"semdis_test_versions\" FOR UPDATE", holder, transaction))
        {
            await hold.ExecuteNonQueryAsync(Ct);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.RemoveScopeAsync(s_scope, timeout.Token));
        await transaction.RollbackAsync(Ct);

        Assert.True((await store.FindExactAsync(s_scope, Question, Ct)).IsHit);
        Assert.Equal(1, await store.GetScopeVersionAsync(s_scope, Ct));
    }

    [Theory]
    [InlineData("orders\"; DROP TABLE x; --")]
    [InlineData("a b")]
    [InlineData("caf\u00E9")]
    [InlineData("")]
    [InlineData("a234567890123456789012345678901234567890123456789")]
    public void CacheName_ThatIsNotAPlainIdentifier_IsRejected(string name)
    {
        var factory = new PgVectorStoreFactory(NpgsqlDataSource.Create("Host=localhost"));

        ArgumentException error = Assert.Throws<ArgumentException>(() => Create(factory, name));

        Assert.Contains("cannot name a PostgreSQL table", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SchemaName_ThatIsNotAPlainIdentifier_IsRejected()
    {
        var factory = new PgVectorStoreFactory(NpgsqlDataSource.Create("Host=localhost"), new PgVectorStoreOptions { Schema = "public\".x" });

        Assert.Throws<ArgumentException>(() => Create(factory));
    }

    [Fact]
    public async Task OddButValidNames_LongQuestions_HugeTimeToLive_AndWideVectors_Work()
    {
        database.RequireDatabase();
        var factory = new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = "Odd-Schema_" + Guid.NewGuid().ToString("N")[..8] });
        ISemdisStore store = Create(factory, "Chat-Answers_2");
        string longQuestion = string.Concat(Enumerable.Repeat("Where is my order? ", 1000)); // far above the 2.7 kB btree row limit

        CacheEntry stored = await store.StoreAsync(s_scope, longQuestion, s_answer, Axis(), new CacheEntryOptions { TimeToLive = TimeSpan.MaxValue }, Ct);
        CacheLookupResult hit = await store.FindExactAsync(s_scope, longQuestion, Ct);

        Assert.Equal(stored.Id, hit.Entry?.Id);
        Assert.Equal(longQuestion, hit.Entry?.Question);
        Assert.Equal(stored.ExpiresAt, hit.Entry?.ExpiresAt);
        Assert.True(hit.Entry?.ExpiresAt > _clock.GetUtcNow().AddYears(7000));
        Assert.True((await store.GetStatsAsync(Ct)).EstimatedBytes > 0);

        // Above 2,000 dimensions pgvector has no HNSW index, so the table has none and search is exact.
        ISemdisStore wide = Create(factory, "wide", dimensions: 2001);
        CacheScope wideScope = ScopeFor("contoso", 2001);
        float[] vector = new float[2001];
        vector[7] = 1f;
        await wide.StoreAsync(wideScope, Question, s_answer, vector, cancellationToken: Ct);
        Assert.Equal(1f, (await wide.FindSimilarAsync(wideScope, vector, cancellationToken: Ct)).Similarity);
    }

    // Built at run time: attribute arguments are stored as UTF-8, which would replace an unpaired surrogate before the test sees it.
    public static TheoryData<string> UnstorableTexts => ["nul \u0000 inside", "lone \uD800 surrogate", "swapped \uDC00\uD800 pair"];

    [Theory]
    [MemberData(nameof(UnstorableTexts))]
    public async Task TextPostgreSqlCannotHold_FailsWithTheDriverException_AndNothingIsStored(string text)
    {
        database.RequireDatabase();
        ISemdisStore store = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = PostgresFixture.NewSchema() }));

        // PostgreSQL refuses U+0000; Npgsql's strict UTF-8 encoder refuses an unpaired surrogate. Neither is changed and stored.
        Exception error = await Assert.ThrowsAnyAsync<Exception>(async () => await store.StoreAsync(s_scope, Question, new CachedResponse(text), Axis(), cancellationToken: Ct));

        Assert.True(error is PostgresException or EncoderFallbackException, error.ToString());
        Assert.Equal(0, (await store.GetStatsAsync(Ct)).EntryCount);
    }

    [Fact]
    public async Task NonAsciiText_RoundTripsUnchanged()
    {
        database.RequireDatabase();
        ISemdisStore store = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = PostgresFixture.NewSchema() }));
        const string text = "Caf\u00E9 \uD83D\uDE00 \u0130stanbul \uFFFD";

        await store.StoreAsync(s_scope, text, new CachedResponse(text), Axis(), new CacheEntryOptions { Tags = [text] }, Ct);
        CacheEntry? found = (await store.FindExactAsync(s_scope, text, Ct)).Entry;

        Assert.Equal((text, text, text), (found?.Question, found?.Response.Text, found?.Tags.Single()));
    }

    [Fact]
    public async Task LostConnection_FailsWithTheDriverException_NotAMiss()
    {
        await using NpgsqlDataSource nowhere = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=2");
        ISemdisStore store = Create(new PgVectorStoreFactory(nowhere));

        await Assert.ThrowsAsync<NpgsqlException>(async () => await store.FindExactAsync(s_scope, Question, Ct));
    }

    [Fact]
    public void Factory_RefusesNoDataSource_AndReportsItsCapabilities()
    {
        Assert.Throws<ArgumentNullException>(() => new PgVectorStoreFactory(null!));
        Assert.Throws<ArgumentNullException>(() => new PgVectorStore(null!, Context("test", Dimensions)));
        Assert.Equal(
            StoreCapabilities.Baseline | StoreCapabilities.Tags | StoreCapabilities.TimeToLive,
            new PgVectorStoreFactory(NpgsqlDataSource.Create("Host=localhost")).Capabilities);
    }

    private static CacheScope ScopeFor(string tenant, int dimensions = Dimensions) => new()
    {
        TenantId = tenant,
        AuthorizationScope = "role:customer",
        KnowledgeRevision = "kb-1",
        RequestContext = "test:v1",
        EmbeddingModel = "test-model",
        EmbeddingDimensions = dimensions,
    };

    private static float[] Axis()
    {
        float[] vector = new float[Dimensions];
        vector[0] = 1f;
        return vector;
    }

    private StoreCreationContext Context(string name, int dimensions) => new(name, s_settings, new EmbedderIdentity("test-model", dimensions), Services: null, _clock);

    private ISemdisStore Create(PgVectorStoreFactory factory, string name = "test", int dimensions = Dimensions) => factory.Create(Context(name, dimensions));
}
