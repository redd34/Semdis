using System.Globalization;
using Npgsql;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Storage.PostgreSql.Tests;

/// <summary>The column for sources: a table made before there was one, and application instances that do not know or use it.</summary>
public sealed partial class PgVectorStoreTests
{
    private static readonly CachedResponse s_withSource = new("with source", [new CachedSource("a")]);

    private ISemdisStore Open(string schema, bool keepSources, bool createSchema = true) =>
        new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = schema, CreateSchema = createSchema })
            .Create(Context("test", Dimensions) with { Settings = s_settings with { KeepSources = keepSources } });

    // As 0.1.0-preview.4 made it: the same table without the column.
    private async Task<string> OldTableAsync()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        ISemdisStore store = Open(schema, keepSources: false);
        await store.GetStatsAsync(Ct);
        await ExecuteAsync(database.DataSource, $"ALTER TABLE \"{schema}\".\"semdis_test\" DROP COLUMN sources");
        return schema;
    }

    private async Task<bool> HasColumnAsync(string schema)
    {
        await using NpgsqlCommand command = database.DataSource.CreateCommand("SELECT count(*) FROM information_schema.columns WHERE table_schema = $1 AND column_name = 'sources'");
        command.Parameters.AddWithValue(schema);
        return (long)(await command.ExecuteScalarAsync(Ct))! == 1;
    }

    [Fact]
    public async Task OldTable_IsUsedUnchanged_ByACacheThatSavesNoSources()
    {
        string schema = await OldTableAsync();
        ISemdisStore store = Open(schema, keepSources: false);

        await store.StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct);

        Assert.True((await store.FindExactAsync(s_scope, Question, Ct)).IsHit);
        Assert.True((await store.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct)).IsHit);
        Assert.False(await HasColumnAsync(schema));
    }

    [Fact]
    public async Task OldTable_GetsTheColumn_WhenTheCacheSavesSources_AndKeepsItsRows()
    {
        string schema = await OldTableAsync();
        CacheScope lists = ScopeFor("lists");
        ISemdisStore old = Open(schema, keepSources: false);
        await old.StoreAsync(s_scope, "old", s_answer, Axis(), cancellationToken: Ct);

        ISemdisStore store = Open(schema, keepSources: true);
        await store.StoreAsync(s_scope, Question, s_withSource, Axis(), cancellationToken: Ct);
        await store.StoreAsync(lists, "list", new CachedResponse([new CachedSource("a")]), Axis(), cancellationToken: Ct);

        Assert.Empty((await store.FindExactAsync(s_scope, "old", Ct)).Entry!.Response.Sources);
        Assert.Single((await store.FindExactAsync(s_scope, Question, Ct)).Entry!.Response.Sources);

        // An instance that started before the column was added. It must not take a list for an empty answer.
        Assert.True((await old.FindExactAsync(s_scope, Question, Ct)).IsHit);
        Assert.False((await old.FindExactAsync(lists, "list", Ct)).IsHit);
        Assert.False((await old.FindSimilarAsync(lists, Axis(), cancellationToken: Ct)).IsHit);
    }

    [Fact]
    public async Task OldTable_WithoutCreateSchema_FailsWithTheStatementThatAddsTheColumn()
    {
        string schema = await OldTableAsync();
        ISemdisStore store = Open(schema, keepSources: true, createSchema: false);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.GetStatsAsync(Ct));

        string statement = $"ALTER TABLE \"{schema}\".\"semdis_test\" ADD COLUMN IF NOT EXISTS sources text";
        Assert.Contains(statement, error.Message, StringComparison.Ordinal);
        await ExecuteAsync(database.DataSource, statement);
        Assert.Equal(0, (await store.GetStatsAsync(Ct)).EntryCount);
    }

    // What an older version of the application does: it replaces the answer and its id, and leaves the column it does not know.
    [Fact]
    public async Task AnswerReplacedByAnOlderVersion_DoesNotGetTheSourcesOfTheOldAnswer()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        ISemdisStore store = Open(schema, keepSources: true);
        await store.StoreAsync(s_scope, Question, s_withSource, Axis(), cancellationToken: Ct);

        await ExecuteAsync(database.DataSource, $"UPDATE \"{schema}\".\"semdis_test\" SET id = gen_random_uuid(), response = 'newer'");

        CachedResponse found = (await store.FindExactAsync(s_scope, Question, Ct)).Entry!.Response;
        Assert.Equal("newer", found.Text);
        Assert.Empty(found.Sources);
    }

    [Theory]
    [InlineData("sources || '}'")]
    [InlineData("substr(sources, 5)")]
    [InlineData("'x'")]
    public async Task SourcesThatCannotBeRead_MakeTheEntryAMiss(string damaged)
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        ISemdisStore store = Open(schema, keepSources: true);
        await store.StoreAsync(s_scope, Question, s_withSource, Axis(), cancellationToken: Ct);

        await ExecuteAsync(database.DataSource, $"UPDATE \"{schema}\".\"semdis_test\" SET sources = {damaged}");

        Assert.False((await store.FindExactAsync(s_scope, Question, Ct)).IsHit);
        Assert.False((await store.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct)).IsHit);
    }

    // A waiting ALTER TABLE makes every later query of the table wait behind it, so it must give up soon. So must the instances behind it.
    [Theory]
    [InlineData("DELETE FROM \"{0}\".\"semdis_test\"")]
    [InlineData("SELECT pg_advisory_xact_lock(6004223744205390739)")]
    public async Task ColumnIsNotWaitedForLong_WhenSomeoneHoldsALock_AndIsAddedLater(string holdLock)
    {
        string schema = await OldTableAsync();
        ISemdisStore store = Open(schema, keepSources: true);
        await using (NpgsqlConnection busy = await database.DataSource.OpenConnectionAsync(Ct))
        {
            await using NpgsqlTransaction writing = await busy.BeginTransactionAsync(Ct);
            await using var write = new NpgsqlCommand(string.Format(CultureInfo.InvariantCulture, holdLock, schema), busy, writing);
            await write.ExecuteNonQueryAsync(Ct);

            PostgresException error = await Assert.ThrowsAsync<PostgresException>(async () => await store.GetStatsAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(20), Ct));
            Assert.Equal(PostgresErrorCodes.LockNotAvailable, error.SqlState);
        }

        Assert.Equal(0, (await store.GetStatsAsync(Ct)).EntryCount);
        Assert.True(await HasColumnAsync(schema));
    }

    [Fact]
    public async Task CacheThatNoLongerSavesSources_ReturnsAnswersWithoutThem_AndNoLists()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        ISemdisStore before = Open(schema, keepSources: true);
        await before.StoreAsync(s_scope, Question, s_withSource, Axis(), cancellationToken: Ct);
        await before.StoreAsync(s_scope, "list", new CachedResponse([new CachedSource("a")]), Axis(), cancellationToken: Ct);

        ISemdisStore now = Open(schema, keepSources: false);

        Assert.Empty((await now.FindExactAsync(s_scope, Question, Ct)).Entry!.Response.Sources);
        Assert.False((await now.FindExactAsync(s_scope, "list", Ct)).IsHit);

        // An answer it replaces does not leave its sources in the database.
        await now.StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct);
        await using NpgsqlCommand left = database.DataSource.CreateCommand($"SELECT count(sources) FROM \"{schema}\".\"semdis_test\" WHERE question = '{Question.Replace("'", "''", StringComparison.Ordinal)}'");
        Assert.Equal(0L, await left.ExecuteScalarAsync(Ct));
    }
}
