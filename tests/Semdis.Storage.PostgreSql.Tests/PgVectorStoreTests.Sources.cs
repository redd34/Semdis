using Npgsql;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;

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
        ISemdisStore old = Open(schema, keepSources: false);
        await old.StoreAsync(s_scope, "old", s_answer, Axis(), cancellationToken: Ct);

        ISemdisStore store = Open(schema, keepSources: true);
        await store.StoreAsync(s_scope, Question, s_withSource, Axis(), cancellationToken: Ct);

        Assert.Empty((await store.FindExactAsync(s_scope, "old", Ct)).Entry!.Response.Sources);
        Assert.Single((await store.FindExactAsync(s_scope, Question, Ct)).Entry!.Response.Sources);
        Assert.True((await old.FindExactAsync(s_scope, Question, Ct)).IsHit); // an instance that started before the column was added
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

    // The writer that does not use the column sends what an older version sends: it replaces the answer and its id, and leaves the column.
    [Fact]
    public async Task AnswerReplacedByAWriterThatDoesNotKnowTheColumn_DoesNotGetTheSourcesOfTheOldAnswer()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        ISemdisStore store = Open(schema, keepSources: true);
        await store.StoreAsync(s_scope, Question, s_withSource, Axis(), cancellationToken: Ct);

        await Open(schema, keepSources: false).StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct);

        CachedResponse found = (await store.FindExactAsync(s_scope, Question, Ct)).Entry!.Response;
        Assert.Equal(s_answer.Text, found.Text);
        Assert.Empty(found.Sources);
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
    }
}
