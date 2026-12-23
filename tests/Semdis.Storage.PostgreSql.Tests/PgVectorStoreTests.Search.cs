using Npgsql;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Storage.PostgreSql.Tests;

/// <summary>Semantic search is exact inside the scope, whatever other scopes hold and whatever vector index the table has.</summary>
public sealed partial class PgVectorStoreTests
{
    [Fact]
    public async Task IdenticalVectorsInOtherScopes_NeverHideAStoredMatch_EvenOnATableWithAnHnswIndex()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        await using NpgsqlDataSource source = PreferringTheVectorIndex();
        ISemdisStore store = Create(new PgVectorStoreFactory(source, new PgVectorStoreOptions { Schema = schema }));
        await store.GetStatsAsync(Ct);
        await ExecuteAsync(source, $"CREATE INDEX \"semdis_test$hnsw\" ON \"{schema}\".\"semdis_test\" USING hnsw (embedding vector_ip_ops)"); // 0.1.0-preview.2 made it
        await FillOtherScopesAsync(source, schema);
        CacheEntry stored = await store.StoreAsync(s_scope, Question, s_answer, NearAxis(), cancellationToken: Ct);

        CacheLookupResult found = await store.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct);

        Assert.Equal(stored.Id, found.Entry?.Id);
        Assert.Equal(0.95f, found.Similarity, 0.001f);
        Assert.Equal(0L, await VectorIndexScansAsync(source, schema));
    }

    [Fact]
    public async Task UseHnswIndex_AddsTheIndexToAnExistingTable_AndSearchesWithIt()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        await using NpgsqlDataSource source = PreferringTheVectorIndex();
        CacheEntry stored = await Create(new PgVectorStoreFactory(source, new PgVectorStoreOptions { Schema = schema })).StoreAsync(s_scope, Question, s_answer, NearAxis(), cancellationToken: Ct);

        CacheLookupResult found = await Create(new PgVectorStoreFactory(source, new PgVectorStoreOptions { Schema = schema, UseHnswIndex = true })).FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct);

        Assert.Equal(stored.Id, found.Entry?.Id);
        Assert.Equal(1L, await VectorIndexScansAsync(source, schema));
    }

    [Fact]
    public async Task NewTable_KeepsTheEmbeddingAndTheScopeInTheRow()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();

        await Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = schema })).GetStatsAsync(Ct);

        Assert.Equal("embedding:m scope:m", await StorageAsync(schema));
    }

    [Fact]
    public async Task ExistingTable_KeepsItsStorage_WhenTheStoreAddsAnIndex()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        await Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = schema })).GetStatsAsync(Ct);
        await ExecuteAsync(database.DataSource, $"ALTER TABLE \"{schema}\".semdis_test ALTER COLUMN embedding SET STORAGE EXTERNAL, ALTER COLUMN scope SET STORAGE EXTENDED"); // an older version made it

        await Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = schema, UseHnswIndex = true })).GetStatsAsync(Ct);

        Assert.Equal("embedding:e scope:x", await StorageAsync(schema));
    }

    [Fact]
    public async Task VectorWiderThanAPage_IsStoredAndFound()
    {
        database.RequireDatabase();
        const int dimensions = 3072; // 12 kB; a page is 8 kB
        CacheScope scope = ScopeFor("contoso", dimensions);
        ISemdisStore store = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = database.NewSchema() }), dimensions: dimensions);
        float[] vector = [.. Enumerable.Range(1, dimensions).Select(i => MathF.Sin(i))]; // no zeros or repeats, so compression cannot make it fit

        CacheEntry stored = await store.StoreAsync(scope, Question, s_answer, vector, cancellationToken: Ct);
        CacheLookupResult found = await store.FindSimilarAsync(scope, vector, cancellationToken: Ct);

        Assert.Equal(stored.Id, found.Entry?.Id);
        Assert.Equal(1f, found.Similarity);
    }

    // How PostgreSQL stores the columns an exact search reads: m is MAIN, e is EXTERNAL, x is EXTENDED.
    private async Task<string> StorageAsync(string schema)
    {
        await using NpgsqlCommand read = database.DataSource.CreateCommand(
            "SELECT string_agg(attname || ':' || attstorage::text, ' ' ORDER BY attname) FROM pg_attribute WHERE attrelid = to_regclass($1) AND attname IN ('embedding', 'scope')");
        read.Parameters.Add(new NpgsqlParameter<string> { TypedValue = $"\"{schema}\".semdis_test" });
        return (string)(await read.ExecuteScalarAsync(Ct))!;
    }

    // One connection, so its statistics can be flushed, on which every plan but the vector index's is priced out: a query that can use the index does.
    private NpgsqlDataSource PreferringTheVectorIndex() => NpgsqlDataSource.Create(
        new NpgsqlConnectionStringBuilder(database.ConnectionString) { MaxPoolSize = 1, Options = "-c enable_sort=off -c enable_seqscan=off" }.ConnectionString);

    // 2,000 other scopes that each hold the same question, so the same vector: the nearest one to Axis() there is.
    private static Task FillOtherScopesAsync(NpgsqlDataSource source, string schema) => ExecuteAsync(
        source,
        $"INSERT INTO \"{schema}\".\"semdis_test\" SELECT gen_random_uuid(), 'other-' || i, '\\x00', 'q', 'a', '[1,0,0,0,0,0,0,0]', '{{}}', NULL, now() FROM generate_series(1, 2000) i");

    private static async Task<long> VectorIndexScansAsync(NpgsqlDataSource source, string schema)
    {
        await ExecuteAsync(source, "SELECT pg_stat_force_next_flush()");
        await using NpgsqlCommand scans = source.CreateCommand("SELECT coalesce(sum(idx_scan), 0)::bigint FROM pg_stat_user_indexes WHERE schemaname = $1 AND indexrelname = 'semdis_test$hnsw'");
        scans.Parameters.Add(new NpgsqlParameter<string> { TypedValue = schema });
        return (long)(await scans.ExecuteScalarAsync(Ct))!;
    }

    private static async Task ExecuteAsync(NpgsqlDataSource source, string sql)
    {
        await using NpgsqlCommand command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // A unit vector with a cosine similarity of 0.95 to Axis().
    private static float[] NearAxis()
    {
        float[] vector = new float[Dimensions];
        vector[0] = 0.95f;
        vector[1] = MathF.Sqrt(1f - (0.95f * 0.95f));
        return vector;
    }
}
