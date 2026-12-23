using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Testing.Conformance;
using SQLitePCL;

namespace Semdis.Storage.Sqlite.Tests;

/// <summary>A database file in a folder of its own. It needs no server, so these tests run on every operating system.</summary>
public sealed class DatabaseFile : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("semdis-sqlite-");

    public string ConnectionString => "Data Source=" + Path.Combine(_folder.FullName, "semdis.db");

    /// <summary>Closes the pooled connections of the file, as a process that ends does.</summary>
    public static void Close(string connectionString)
    {
        using var connection = new SqliteConnection(connectionString);
        SqliteConnection.ClearPool(connection);
    }

    public void Dispose()
    {
        // Windows does not delete an open file, and a pooled connection keeps it open.
        Close(ConnectionString);
        _folder.Delete(recursive: true);
    }
}

/// <summary>
/// Runs the whole conformance kit against SQLite, each test on a new database file. The size-limit tests are skipped (the store does not
/// report <c>SizeLimits</c>), as are the two refusal tests (it keeps tags and expiry).
/// </summary>
public sealed class SqliteConformanceTests : SemdisStoreConformanceTests, IDisposable
{
    private readonly DatabaseFile _file = new();

    protected override bool SharesDataBetweenStores => true;

    private string ConnectionString => _file.ConnectionString + ";Default Timeout=60";

    // Some tests write from many threads at once. SQLite does not serve waiting writers in turn, and on a slow disk one of them can
    // wait past the store's default of 5 seconds, so the kit uses the longer timeout that the documentation advises for bursts.
    public override ISemdisStoreFactory CreateFactory() => new SqliteStoreFactory(ConnectionString);

    public void Dispose()
    {
        DatabaseFile.Close(ConnectionString);
        _file.Dispose();
    }
}

/// <summary>What the conformance kit cannot see: durability, table names, refused databases, locks and the database's size limit.</summary>
public sealed class SqliteStoreTests : IDisposable
{
    private const int Dimensions = 8;
    private const string Question = "How do I return an item?";

    private static readonly StoreSettings s_settings = new(0.9f, ExactMatchMode.Normalized, TimeToLive: null, MaxEntries: null, MaxBytes: null, MaxEntryBytes: null);
    private static readonly CachedResponse s_answer = new("Start a return from the Orders page.");
    private static readonly CacheScope s_scope = new()
    {
        TenantId = "contoso",
        AuthorizationScope = "public",
        KnowledgeRevision = "1",
        RequestContext = "none",
        EmbeddingModel = "test",
        EmbeddingDimensions = Dimensions,
    };

    private readonly DatabaseFile _file = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _file.Dispose();

    [Theory]
    [InlineData("synchronous", 2)]
    [InlineData("fullfsync", 1)]
    public async Task Connections_CommitThroughToTheDisk(string pragma, long expected)
    {
        await Create().StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct);

        // The store runs one call at a time here, so this takes its connection from the pool, settings included.
        await using var connection = new SqliteConnection(_file.ConnectionString);
        await connection.OpenAsync(Ct);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA " + pragma;

        Assert.Equal(expected, await command.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task ReopenedFile_KeepsEntriesAndVersions()
    {
        ISemdisStore before = Create();
        CacheEntry entry = await before.StoreAsync(s_scope, Question, s_answer, Axis(), new CacheEntryOptions { Tags = ["returns"] }, Ct);
        await before.RemoveByTagAsync(s_scope, "nothing", Ct);
        await before.RemoveByTagAsync(s_scope, "nothing", Ct);

        DatabaseFile.Close(_file.ConnectionString);
        ISemdisStore after = Create();

        CacheEntry found = Assert.IsType<CacheEntry>((await after.FindExactAsync(s_scope, Question, Ct)).Entry);
        Assert.Equal(entry.Id, found.Id);
        Assert.Equal(["returns"], found.Tags);
        Assert.Equal(entry.Id, (await after.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct)).Entry?.Id);
        Assert.Equal(2, await after.GetScopeVersionAsync(s_scope, Ct));
    }

    [Fact]
    public async Task CacheNamesThatDifferOnlyInCaseOrQuotes_DoNotShareTables()
    {
        // SQLite compares table names without case.
        string[] names = ["orders", "Orders", "ORDERS", "o\"rders", "o$0022rders"];
        foreach (string name in names)
        {
            await Create(name).StoreAsync(s_scope, Question, new CachedResponse(name), Axis(), cancellationToken: Ct);
        }

        foreach (string name in names)
        {
            ISemdisStore store = Create(name);
            Assert.Equal(name, (await store.FindExactAsync(s_scope, Question, Ct)).Entry?.Response.Text);
            Assert.Equal(1, (await store.GetStatsAsync(Ct)).EntryCount);
        }
    }

    // SQLite looks for a table among the temporary ones first, and a pooled connection keeps those of whoever used it before.
    [Fact]
    public async Task TemporaryTableOnAPooledConnection_DoesNotHideAnInvalidation()
    {
        ISemdisStore store = Create();
        await store.StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct);
        await using (var connection = new SqliteConnection(_file.ConnectionString))
        {
            await connection.OpenAsync(Ct);
            foreach (string table in new[] { "semdis_orders$records", "semdis_orders$states" })
            {
                await using SqliteCommand copy = connection.CreateCommand();
                copy.CommandText = $"CREATE TEMP TABLE \"{table}\" AS SELECT * FROM main.\"{table}\"";
                await copy.ExecuteNonQueryAsync(Ct);
            }
        }

        // Another process, with connections of its own, removes the entry.
        string other = _file.ConnectionString + ";Default Timeout=6";
        Assert.Equal(1, await new SqliteStoreFactory(other).Create(Context("orders")).RemoveScopeAsync(s_scope, Ct));
        DatabaseFile.Close(other);

        Assert.False((await store.FindExactAsync(s_scope, Question, Ct)).IsHit);
        Assert.Equal(1, await store.GetScopeVersionAsync(s_scope, Ct));
    }

    // More than one listing page. With a shared cache, an open reader locks its table against the deletes of the same removal.
    [Theory]
    [InlineData("")]
    [InlineData(";Cache=Shared")]
    public async Task RemovalOfManyEntries_DeletesWhileItLists(string setting)
    {
        string connectionString = _file.ConnectionString + setting;
        ISemdisStore store = new SqliteStoreFactory(connectionString).Create(Context("orders"));
        try
        {
            for (int i = 0; i < 260; i++)
            {
                await store.StoreAsync(s_scope, Question + i, s_answer, Axis(), cancellationToken: Ct);
            }

            Assert.Equal(260, await store.RemoveScopeAsync(s_scope, Ct));
            Assert.Equal(0, (await store.GetStatsAsync(Ct)).EntryCount);
        }
        finally
        {
            DatabaseFile.Close(connectionString);
        }
    }

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("Data Source=")]
    [InlineData("Data Source=semdis-shared;Mode=Memory;Cache=Shared")]
    public async Task DatabaseThatLosesItsEntries_IsRefused(string connectionString)
    {
        ISemdisStore store = new SqliteStoreFactory(connectionString).Create(Context("orders"));

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await store.StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct));

        Assert.Contains("write-ahead logging", refused.Message, StringComparison.Ordinal);
        DatabaseFile.Close(connectionString);
    }

    [Theory]
    [InlineData("", 5)]
    [InlineData(";Default Timeout=1", 1)]
    public async Task LockedDatabase_StillAnswers_AndAWriteGivesUpAfterTheTimeout(string setting, int seconds)
    {
        string connectionString = _file.ConnectionString + setting;
        ISemdisStore store = new SqliteStoreFactory(connectionString).Create(Context("orders"));
        CacheEntry old = await store.StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct);

        try
        {
            await using var other = new SqliteConnection(_file.ConnectionString);
            await other.OpenAsync(Ct);
            await using SqliteTransaction writing = other.BeginTransaction(deferred: false);

            Assert.Equal(old.Id, (await store.FindExactAsync(s_scope, Question, Ct)).Entry?.Id);
            var waited = Stopwatch.StartNew();
            await Assert.ThrowsAsync<SqliteException>(async () => await store.StoreAsync(s_scope, Question, new CachedResponse("new"), Axis(), cancellationToken: Ct));

            // Well under the 30 seconds of the driver, with room for a slow machine.
            Assert.InRange(waited.Elapsed, TimeSpan.FromSeconds(seconds * 0.9), TimeSpan.FromSeconds(seconds + 10));
            await writing.RollbackAsync(Ct);
            Assert.Equal(old.Id, (await store.FindExactAsync(s_scope, Question, Ct)).Entry?.Id);
        }
        finally
        {
            DatabaseFile.Close(connectionString);
        }
    }

    [Fact]
    public async Task EntryOverTheDatabaseLimit_IsRejectedAndKeepsTheOldOne()
    {
        ISemdisStore store = Create();
        CacheEntry old = await store.StoreAsync(s_scope, Question, s_answer, Axis(), cancellationToken: Ct);
        var large = new CachedResponse(new string('a', 4000));

        // The real limit is a gigabyte. The store runs one call at a time here, so it takes this connection from the pool again.
        await using (var connection = new SqliteConnection(_file.ConnectionString))
        {
            await connection.OpenAsync(Ct);
            raw.sqlite3_limit(connection.Handle!, raw.SQLITE_LIMIT_LENGTH, 2000);
        }

        StoreResult result = await store.TryStoreAsync(s_scope, Question, large, Axis(), cancellationToken: Ct);

        Assert.Equal(StoreStatus.RejectedTooLarge, result.Status);
        Assert.Equal(old.Id, (await store.FindExactAsync(s_scope, Question, Ct)).Entry?.Id);
    }

    private static StoreCreationContext Context(string cacheName)
        => new(cacheName, s_settings, new EmbedderIdentity("test", Dimensions), Services: null, TimeProvider.System);

    private static float[] Axis()
    {
        var vector = new float[Dimensions];
        vector[0] = 1f;
        return vector;
    }

    private ISemdisStore Create(string cacheName = "orders") => new SqliteStoreFactory(_file.ConnectionString).Create(Context(cacheName));
}
