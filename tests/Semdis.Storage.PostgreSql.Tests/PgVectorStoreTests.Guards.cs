using Npgsql;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Storage.PostgreSql.Tests;

/// <summary>Argument checks, their order, and the edges of the threshold, name-length and schema checks.</summary>
public sealed partial class PgVectorStoreTests
{
    /// <summary>Every operation that takes a scope, called with the given scope and token.</summary>
    public static TheoryData<string, Func<ISemdisStore, CacheScope, CancellationToken, Task>> ScopedOperations => new()
    {
        { "TryStore", async (store, scope, ct) => await store.TryStoreAsync(scope, Question, s_answer, Axis(), cancellationToken: ct) },
        { "FindExact", async (store, scope, ct) => await store.FindExactAsync(scope, Question, ct) },
        { "FindSimilar", async (store, scope, ct) => await store.FindSimilarAsync(scope, Axis(), cancellationToken: ct) },
        { "GetScopeVersion", async (store, scope, ct) => await store.GetScopeVersionAsync(scope, ct) },
        { "Remove", async (store, scope, ct) => await store.RemoveAsync(scope, Guid.NewGuid(), ct) },
        { "RemoveScope", async (store, scope, ct) => await store.RemoveScopeAsync(scope, ct) },
        { "RemoveByTag", async (store, scope, ct) => await store.RemoveByTagAsync(scope, "refunds", ct) },
    };

    [Theory]
    [MemberData(nameof(ScopedOperations))]
    public async Task NullScope_IsRefusedBeforeTheDatabaseIsTouched(string name, Func<ISemdisStore, CacheScope, CancellationToken, Task> operation)
    {
        ArgumentNullException error = await Assert.ThrowsAsync<ArgumentNullException>(() => operation(Unreachable(), null!, Ct));

        Assert.True(error.ParamName == "scope", name);
    }

    [Theory]
    [MemberData(nameof(ScopedOperations))]
    public async Task CancelledToken_WinsOverABadArgument(string name, Func<ISemdisStore, CacheScope, CancellationToken, Task> operation)
    {
        Exception error = await Assert.ThrowsAnyAsync<Exception>(() => operation(Unreachable(), null!, new CancellationToken(canceled: true)));

        Assert.True(error is OperationCanceledException, name + ": " + error.GetType().Name);
    }

    [Fact]
    public async Task CancelledToken_StopsStatsAndCompaction()
    {
        ISemdisStore store = Unreachable();
        var cancelled = new CancellationToken(canceled: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.GetStatsAsync(cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.CompactAsync(cancelled));
    }

    [Fact]
    public async Task BadQuestionsAndTags_AreRefusedBeforeTheDatabaseIsTouched()
    {
        ISemdisStore store = Unreachable();

        await Assert.ThrowsAsync<ArgumentNullException>(async () => await store.FindExactAsync(s_scope, null!, Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await store.FindExactAsync(s_scope, string.Empty, Ct));
        ArgumentException blank = await Assert.ThrowsAsync<ArgumentException>(async () => await store.TryStoreAsync(s_scope, " \t ", s_answer, Axis(), cancellationToken: Ct));
        Assert.Contains("only white space", blank.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await store.RemoveByTagAsync(s_scope, null!, Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await store.RemoveByTagAsync(s_scope, string.Empty, Ct));
    }

    [Fact]
    public void Constructor_RefusesNoContextAndNoSchemaName()
    {
        NpgsqlDataSource source = NpgsqlDataSource.Create("Host=localhost");

        Assert.Throws<ArgumentNullException>(() => new PgVectorStore(source, null!));
        Assert.Throws<ArgumentNullException>(() => new PgVectorStore(source, Context("test", Dimensions), new PgVectorStoreOptions { Schema = null! }));
    }

    [Fact]
    public void Names_AreAcceptedUpToTheLongestPostgreSqlKeepsWhole()
    {
        // 63 bytes is the longest identifier. The longest derived name is "semdis_" + cache name + "$versions_pkey", so 42 are left.
        Assert.NotNull(Create(new PgVectorStoreFactory(NpgsqlDataSource.Create("Host=localhost"), new PgVectorStoreOptions { Schema = new string('s', 63) }), new string('c', 42)));
        Assert.Throws<ArgumentException>(() => Create(new PgVectorStoreFactory(NpgsqlDataSource.Create("Host=localhost")), new string('c', 43)));
        Assert.Throws<ArgumentException>(() => Create(new PgVectorStoreFactory(NpgsqlDataSource.Create("Host=localhost"), new PgVectorStoreOptions { Schema = new string('s', 64) })));
    }

    [Theory]
    [MemberData(nameof(ScopedOperations))]
    public async Task FirstCall_OfAnyOperation_CreatesTheSchema(string name, Func<ISemdisStore, CacheScope, CancellationToken, Task> operation)
    {
        database.RequireDatabase();
        ISemdisStore store = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = database.NewSchema() }));

        await operation(store, s_scope, Ct);

        Assert.True((await store.GetStatsAsync(Ct)).EntryCount == (name == "TryStore" ? 1 : 0), name);
    }

    [Fact]
    public async Task FirstCall_OfCompaction_CreatesTheSchema()
    {
        database.RequireDatabase();
        ISemdisStore store = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = database.NewSchema() }));

        Assert.Equal(0, await store.CompactAsync(Ct));
    }

    [Fact]
    public async Task ThresholdOfOne_IsAllowed_AndAScoreJustUnderOneFromRoundingIsReportedAsOne()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        ISemdisStore store = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = schema }));
        float[] vector = [1f, 1f, 1f, 0f, 0f, 0f, 0f, 0f]; // each component becomes 1/sqrt(3)
        await store.StoreAsync(s_scope, Question, s_answer, vector, cancellationToken: Ct);

        CacheLookupResult hit = await store.FindSimilarAsync(s_scope, vector, threshold: 1f, Ct);

        // The premise: in single precision this unit vector's product with itself is a little under 1.
        await using NpgsqlCommand raw = database.DataSource.CreateCommand($"SELECT (embedding <#> embedding) * -1 FROM \"{schema}\".\"semdis_test\"");
        Assert.InRange((double)(await raw.ExecuteScalarAsync(Ct))!, 0.9999, 0.99999999);
        Assert.Equal(1f, hit.Similarity);
    }

    [Fact]
    public async Task SchemaCheck_IsMadeOncePerStore_NotOnEveryCall()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        await Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = schema })).GetStatsAsync(Ct);
        ISemdisStore unmanaged = Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = schema, CreateSchema = false }));
        await unmanaged.GetStatsAsync(Ct); // the check passes and is remembered

        await using (NpgsqlCommand drop = database.DataSource.CreateCommand($"DROP INDEX \"{schema}\".\"semdis_test$tags\""))
        {
            await drop.ExecuteNonQueryAsync(Ct);
        }

        // A new unmanaged store refuses the incomplete schema (see MissingIndex_FailsClearlyWithoutCreateSchema_AndIsRecreatedWithIt); this one does not look again.
        await unmanaged.StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct);
        Assert.True((await unmanaged.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct)).IsHit);
    }

    [Theory]
    [InlineData(false, 2000, 4)]
    [InlineData(true, 2000, 5)]
    [InlineData(true, 2001, 4)]
    public async Task VectorIndex_IsBuiltOnlyWhenAskedFor_AndUpTo2000Dimensions(bool useHnswIndex, int dimensions, long expectedIndexes)
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        await Create(new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = schema, UseHnswIndex = useHnswIndex }), dimensions: dimensions).GetStatsAsync(Ct);

        await using NpgsqlCommand count = database.DataSource.CreateCommand("SELECT count(*) FROM pg_index WHERE indisvalid AND indrelid = to_regclass($1)");
        count.Parameters.Add(new NpgsqlParameter<string> { TypedValue = $"\"{schema}\".\"semdis_test\"" });

        Assert.Equal(expectedIndexes, await count.ExecuteScalarAsync(Ct));
    }

    // A store whose database cannot be reached: a call that gets as far as the database fails with an NpgsqlException.
    private ISemdisStore Unreachable() => Create(new PgVectorStoreFactory(NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=2")));
}
