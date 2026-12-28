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
public sealed partial class PgVectorStoreTests(PostgresFixture database)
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
        var options = new PgVectorStoreOptions { Schema = database.NewSchema() };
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
    public async Task ARowKeyedByItsLinesJoinedIntoOne_IsNotAnExactHitForTheOneLineQuestion()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        ISemdisStore store = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = schema }), "orders");
        await store.StoreAsync(s_scope, "a: b: 1", s_answer, Axis(), cancellationToken: Ct);
        Assert.True((await store.FindExactAsync(s_scope, "a: b: 1", Ct)).IsHit);

        // What an older version wrote for the two-line question: the key of the joined line, with the question as given.
        await using NpgsqlCommand update = database.DataSource.CreateCommand($"UPDATE \"{schema}\".semdis_orders SET question = E'a:\\n  b: 1'");
        Assert.Equal(1, await update.ExecuteNonQueryAsync(Ct));

        Assert.False((await store.FindExactAsync(s_scope, "a: b: 1", Ct)).IsHit);
    }

    [Fact]
    public async Task TwoCacheNames_DoNotShareRowsOrVersions()
    {
        database.RequireDatabase();
        var factory = new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = database.NewSchema() });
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
    public async Task CacheNamesThatLookLikeDerivedNames_CoexistWithEveryTableAndIndex()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        var factory = new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = schema, UseHnswIndex = true }); // every index there is
        string[] names = ["foo", "foo_hnsw", "x", "x_versions", "bar", "bar_pkey", "baz_tags", "baz", "q_expiry", "q", "k", "k_key"];

        foreach (string name in names)
        {
            ISemdisStore store = Create(factory, name);
            await store.StoreAsync(s_scope, name, s_answer, Axis(), cancellationToken: Ct);
        }

        foreach (string name in names)
        {
            ISemdisStore store = Create(factory, name);
            Assert.Equal(name, (await store.FindExactAsync(s_scope, name, Ct)).Entry?.Question);
            Assert.Equal(1, (await store.GetStatsAsync(Ct)).EntryCount);
        }

        // Every cache has its two tables, the entries table with its five valid indexes and the versions table with its key.
        await using NpgsqlCommand count = database.DataSource.CreateCommand(
            "SELECT c.relname, count(i.indexrelid) FILTER (WHERE i.indisvalid) FROM pg_class c LEFT JOIN pg_index i ON i.indrelid = c.oid "
            + "WHERE c.relnamespace = to_regnamespace($1) AND c.relkind = 'r' GROUP BY c.relname");
        count.Parameters.Add(new NpgsqlParameter<string> { TypedValue = '"' + schema + '"' });
        var indexes = new Dictionary<string, long>(StringComparer.Ordinal);
        await using (NpgsqlDataReader reader = await count.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                indexes.Add(reader.GetString(0), reader.GetInt64(1));
            }
        }

        Assert.Equal(names.Length * 2, indexes.Count);
        Assert.All(names, name => Assert.Equal(5, indexes["semdis_" + name]));
        Assert.All(names, name => Assert.Equal(1, indexes["semdis_" + name + "$versions"]));
    }

    [Fact]
    public async Task RoleWithOnlyRowRights_WorksWithTheDefaultOptions_OnceTheSchemaExists()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        string role = "r" + Guid.NewGuid().ToString("N");
        var options = new PgVectorStoreOptions { Schema = schema };
        await Create(new PgVectorStoreFactory(database.DataSource, options)).GetStatsAsync(Ct); // the owner creates the schema
        await using (NpgsqlCommand grant = database.DataSource.CreateCommand(
            $"CREATE ROLE \"{role}\" LOGIN PASSWORD 'row-rights'; GRANT USAGE ON SCHEMA \"{schema}\" TO \"{role}\"; "
            + $"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA \"{schema}\" TO \"{role}\""))
        {
            await grant.ExecuteNonQueryAsync(Ct);
        }

        try
        {
            var limited = new NpgsqlConnectionStringBuilder(database.ConnectionString) { Username = role, Password = "row-rights", Pooling = false };
            await using NpgsqlDataSource rowRights = NpgsqlDataSource.Create(limited.ConnectionString);
            ISemdisStore store = Create(new PgVectorStoreFactory(rowRights, options)); // CreateSchema is true by default

            CacheEntry entry = await store.StoreAsync(s_scope, Question, s_answer, Axis(), new CacheEntryOptions { Tags = ["refunds"], TimeToLive = TimeSpan.FromMinutes(1) }, Ct);
            Assert.Equal(entry.Id, (await store.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct)).Entry?.Id);
            Assert.Equal(1, await store.RemoveByTagAsync(s_scope, "refunds", Ct));
            Assert.Equal(0, await store.CompactAsync(Ct));
            Assert.Equal(0, (await store.GetStatsAsync(Ct)).EntryCount);
        }
        finally
        {
            await using NpgsqlCommand drop = database.DataSource.CreateCommand($"DROP OWNED BY \"{role}\"; DROP ROLE \"{role}\"");
            await drop.ExecuteNonQueryAsync(Ct);
        }
    }

    [Fact]
    public async Task Compaction_InBatches_RacingOtherCompactionsAndInvalidations_DeletesEachRowOnce()
    {
        database.RequireDatabase();
        var factory = new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = database.NewSchema() });
        ISemdisStore store = Create(factory);
        CacheScope[] scopes = [ScopeFor("a"), ScopeFor("b"), ScopeFor("c")];
        const int perScope = 900; // 2,700 expired rows: more than two compaction batches
        var ttl = new CacheEntryOptions { TimeToLive = TimeSpan.FromMinutes(1) };
        await Parallel.ForEachAsync(
            Enumerable.Range(0, perScope * scopes.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = Ct },
            async (i, ct) => await store.StoreAsync(scopes[i % scopes.Length], Question + i, s_answer, Axis(), ttl, ct));
        _clock.Advance(TimeSpan.FromMinutes(1));

        Task<int>[] work =
        [
            .. Enumerable.Range(0, 4).Select(_ => Task.Run(async () => await Create(factory).CompactAsync(Ct), Ct)),
            .. scopes.Select(scope => Task.Run(async () => await store.RemoveScopeAsync(scope, Ct), Ct)),
        ];
        int[] deleted = await Task.WhenAll(work);

        Assert.Equal(perScope * scopes.Length, deleted.Sum());
        Assert.Equal(0, (await store.GetStatsAsync(Ct)).EntryCount);
    }

    [Fact]
    public async Task ProcessesStartingTogether_CreateTheSchemaOnce_AndAllWork()
    {
        database.RequireDatabase();
        var options = new PgVectorStoreOptions { Schema = database.NewSchema() };

        // Eight "processes": each has its own data source and factory, and all make their first call at once.
        NpgsqlDataSource[] sources = [.. Enumerable.Range(0, 8).Select(_ => NpgsqlDataSource.Create(database.ConnectionString))];
        try
        {
            await Task.WhenAll(sources.Select(source => Task.Run(async () => await Create(new PgVectorStoreFactory(source, options)).StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct), Ct)));
        }
        finally
        {
            foreach (NpgsqlDataSource source in sources)
            {
                await source.DisposeAsync();
            }
        }

        Assert.Equal(1, (await Create(new PgVectorStoreFactory(database.DataSource, options)).GetStatsAsync(Ct)).EntryCount);
    }

    [Fact]
    public async Task MissingIndex_FailsClearlyWithoutCreateSchema_AndIsRecreatedWithIt()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        var managed = new PgVectorStoreOptions { Schema = schema };
        await Create(new PgVectorStoreFactory(database.DataSource, managed)).GetStatsAsync(Ct);
        await using (NpgsqlCommand drop = database.DataSource.CreateCommand($"DROP INDEX \"{schema}\".\"semdis_test$tags\""))
        {
            await drop.ExecuteNonQueryAsync(Ct);
        }

        ISemdisStore unmanaged = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = schema, CreateSchema = false }));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await unmanaged.GetStatsAsync(Ct));

        await Create(new PgVectorStoreFactory(database.DataSource, managed)).GetStatsAsync(Ct);
        Assert.Equal(0, (await unmanaged.GetStatsAsync(Ct)).EntryCount);
    }

    [Fact]
    public async Task ExistingTableWithOtherDimensions_FailsClearlyAndIsNotChanged()
    {
        database.RequireDatabase();
        var factory = new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = database.NewSchema() });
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
        string schema = database.NewSchema();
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
        ISemdisStore store = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = database.NewSchema() }));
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
        string schema = database.NewSchema();
        ISemdisStore store = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = schema }));
        await store.StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct);
        await store.RemoveByTagAsync(s_scope, "nothing", Ct);

        // Another session holds the scope's version row, so the invalidation waits on the database until it is cancelled.
        await using NpgsqlConnection holder = await database.DataSource.OpenConnectionAsync(Ct);
        await using NpgsqlTransaction transaction = await holder.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand($"SELECT version FROM \"{schema}\".\"semdis_test$versions\" FOR UPDATE", holder, transaction))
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
        var factory = new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = database.NewSchema("Odd-Schema_") });
        ISemdisStore store = Create(factory, "Chat-Answers_2");
        string longQuestion = string.Concat(Enumerable.Repeat("Where is my order? ", 1000)); // far above the 2.7 kB btree row limit

        CacheEntry stored = await store.StoreAsync(s_scope, longQuestion, s_answer, Axis(), new CacheEntryOptions { TimeToLive = TimeSpan.MaxValue }, Ct);
        CacheLookupResult hit = await store.FindExactAsync(s_scope, longQuestion, Ct);

        Assert.Equal(stored.Id, hit.Entry?.Id);
        Assert.Equal(longQuestion, hit.Entry?.Question);
        Assert.Equal(stored.ExpiresAt, hit.Entry?.ExpiresAt);
        Assert.True(hit.Entry?.ExpiresAt > _clock.GetUtcNow().AddYears(7000));
        Assert.True((await store.GetStatsAsync(Ct)).EstimatedBytes > 0);

        // Above 2,000 dimensions pgvector has no HNSW index, so the table has none and search is exact even with the option on.
        ISemdisStore wide = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = database.NewSchema(), UseHnswIndex = true }), "wide", dimensions: 2001);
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
        ISemdisStore store = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = database.NewSchema() }));

        // PostgreSQL refuses U+0000; Npgsql's strict UTF-8 encoder refuses an unpaired surrogate. Neither is changed and stored.
        Exception error = await Assert.ThrowsAnyAsync<Exception>(async () => await store.StoreAsync(s_scope, Question, new CachedResponse(text), Axis(), cancellationToken: Ct));

        Assert.True(error is PostgresException or EncoderFallbackException, error.ToString());
        Assert.Equal(0, (await store.GetStatsAsync(Ct)).EntryCount);
    }

    [Fact]
    public async Task NonAsciiText_RoundTripsUnchanged()
    {
        database.RequireDatabase();
        ISemdisStore store = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = database.NewSchema() }));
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
            StoreCapabilities.Baseline | StoreCapabilities.Tags | StoreCapabilities.TimeToLive | StoreCapabilities.Sources | StoreCapabilities.TenantRemoval,
            new PgVectorStoreFactory(NpgsqlDataSource.Create("Host=localhost")).Capabilities);
    }

    private static CacheScope ScopeFor(string tenant, int dimensions = Dimensions, string revision = "kb-1") => new()
    {
        TenantId = tenant,
        AuthorizationScope = "role:customer",
        KnowledgeRevision = revision,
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
