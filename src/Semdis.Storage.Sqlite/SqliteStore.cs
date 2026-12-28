using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Stores;
using Semdis.Storage.Sqlite.Constants;

namespace Semdis.Storage.Sqlite;

/// <summary>
/// A store in one SQLite database file, with two tables for each cache. Entries, invalidations and scope versions survive a restart,
/// and several processes on ONE host can share the file. It is not for a file on a network share, where SQLite's locks and
/// write-ahead log do not work.
/// </summary>
/// <remarks>
/// <para>
/// The database uses write-ahead logging and every connection commits with <c>synchronous=FULL</c> and <c>fullfsync=ON</c>, so a
/// write or a removal that returned is still there after a power loss, as far as the drive keeps its promises. On macOS this makes
/// each commit take milliseconds. An in-memory or temporary database is refused. Only one write runs at a time in the whole file.
/// </para>
/// <para>
/// The SQLite driver is synchronous. A call runs on the calling thread, and a wait for a lock does not observe cancellation: it ends
/// when the lock is free or after the <c>Default Timeout</c> of the connection string, which is 30 seconds when it is not set.
/// A <see cref="SqliteException"/> then reports that the database is locked.
/// Waiting writers are not served in turn, so in a burst of many writes some can fail this way and change nothing, the more so where a
/// commit is slow. A larger <c>Default Timeout</c> gives them longer, and a smaller one frees a blocked thread sooner.
/// </para>
/// <para>
/// A semantic lookup reads every entry of its scope and scores it here, so it is exact and its time grows with the size of the scope.
/// Removing by id or by tag and removing a scope also go through every entry of the scope, and <c>Compact</c> through every entry of
/// the cache.
/// </para>
/// <para>
/// SQLite holds at most 1,000,000,000 bytes in one entry. A larger one is rejected: <c>StoreAsync</c> throws
/// <see cref="CacheEntryTooLargeException"/> and <c>TryStoreAsync</c> reports <see cref="StoreStatus.RejectedTooLarge"/>.
/// </para>
/// </remarks>
[Experimental(SqliteConstants.ExperimentalId)]
public class SqliteStore : SemdisStoreBase
{
    private readonly string _connectionString;
    private readonly string _records;
    private readonly string _states;

    /// <summary>Initializes a new instance of the <see cref="SqliteStore"/> class. The database is first opened by the first operation.</summary>
    /// <param name="connectionString">A Microsoft.Data.Sqlite connection string that names a database file.</param>
    /// <param name="context">The cache the store is built for. Its name keeps its tables apart from those of other caches.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The connection string is empty or not valid.</exception>
    public SqliteStore(string connectionString, StoreCreationContext context)
        : base(context)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _ = new SqliteConnectionStringBuilder(connectionString); // Refuses a string that is not valid here, not at the first operation.
        _connectionString = connectionString;
        string table = SqliteConstants.Names.TablePrefix + Encode(context.CacheName);
        _records = Quote(table + SqliteConstants.Names.RecordsSuffix);
        _states = Quote(table + SqliteConstants.Names.StatesSuffix);
    }

    /// <inheritdoc/>
    protected override bool KeepsTenants => true;

    /// <inheritdoc/>
    protected override async ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        using SqliteConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        using (SqliteCommand journal = Command(connection, SqliteConstants.Sql.UseWriteAheadLog, _records))
        {
            var mode = (string?)await journal.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (!string.Equals(mode, SqliteConstants.Names.WriteAheadLog, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, SqliteConstants.Messages.NotDurable, mode));
            }
        }

        using SqliteCommand records = Command(connection, SqliteConstants.Sql.CreateRecords, _records);
        await records.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        using SqliteCommand states = Command(connection, SqliteConstants.Sql.CreateStates, _states);
        await states.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreScopeState?> ReadStateAsync(string scope, CancellationToken cancellationToken)
    {
        using SqliteConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        using SqliteCommand command = Command(connection, SqliteConstants.Sql.ReadState, _states);
        command.Parameters.AddWithValue(SqliteConstants.Parameters.Scope, scope);
        using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? new StoreScopeState(reader.GetInt64(0), reader.GetString(1)) : null;
    }

    /// <inheritdoc/>
    protected override async ValueTask<bool> TryWriteStateAsync(string scope, StoreScopeState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        using SqliteConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);

        // One statement, so it is atomic without a transaction of its own.
        using SqliteCommand command = Command(connection, state.Version == 1 ? SqliteConstants.Sql.InsertState : SqliteConstants.Sql.UpdateState, _states);
        command.Parameters.AddWithValue(SqliteConstants.Parameters.Scope, scope);
        command.Parameters.AddWithValue(SqliteConstants.Parameters.Version, state.Version);
        command.Parameters.AddWithValue(SqliteConstants.Parameters.Data, state.Data);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreRecord?> ReadRecordAsync(string scope, string key, CancellationToken cancellationToken)
    {
        using SqliteConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        using SqliteCommand command = Command(connection, SqliteConstants.Sql.ReadRecord, _records);
        command.Parameters.AddWithValue(SqliteConstants.Parameters.Scope, scope);
        command.Parameters.AddWithValue(SqliteConstants.Parameters.Key, key);
        using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Record(reader, withContent: true) : null;
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreWriteOutcome> WriteRecordAsync(StoreRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        using SqliteConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Takes the write lock at once (BEGIN IMMEDIATE), so what is read here is still true at the upsert.
            using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
            using SqliteCommand exists = Command(connection, SqliteConstants.Sql.RecordExists, _records);
            exists.Parameters.AddWithValue(SqliteConstants.Parameters.Scope, record.Scope);
            exists.Parameters.AddWithValue(SqliteConstants.Parameters.Key, record.Key);
            bool existed = (long)(await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))! != 0;

            using SqliteCommand upsert = Command(connection, SqliteConstants.Sql.Upsert, _records);
            upsert.Parameters.AddWithValue(SqliteConstants.Parameters.Scope, record.Scope);
            upsert.Parameters.AddWithValue(SqliteConstants.Parameters.Key, record.Key);
            upsert.Parameters.AddWithValue(SqliteConstants.Parameters.Id, record.EntryId);
            upsert.Parameters.AddWithValue(SqliteConstants.Parameters.Version, record.ScopeVersion);
            upsert.Parameters.AddWithValue(SqliteConstants.Parameters.Question, record.Question);
            upsert.Parameters.AddWithValue(SqliteConstants.Parameters.Response, record.Response);
            upsert.Parameters.AddWithValue(SqliteConstants.Parameters.Sources, (object?)record.Sources ?? DBNull.Value);
            upsert.Parameters.AddWithValue(SqliteConstants.Parameters.Tenant, (object?)record.Tenant ?? DBNull.Value);
            upsert.Parameters.AddWithValue(SqliteConstants.Parameters.Details, (object?)record.Details ?? DBNull.Value);
            upsert.Parameters.AddWithValue(SqliteConstants.Parameters.Tags, WriteTags(record.Tags));
            upsert.Parameters.AddWithValue(SqliteConstants.Parameters.Embedding, BytesOf(record.Embedding.Span));
            upsert.Parameters.AddWithValue(SqliteConstants.Parameters.Expires, record.ExpiresAt);
            if (await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
            {
                return StoreWriteOutcome.Superseded;
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return existed ? StoreWriteOutcome.Replaced : StoreWriteOutcome.Inserted;
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == SqliteConstants.ErrorCodes.TooBig)
        {
            long bytes = Encoding.UTF8.GetByteCount(record.Question) + (long)Encoding.UTF8.GetByteCount(record.Response) + Encoding.UTF8.GetByteCount(record.Sources ?? string.Empty) + ((long)record.Embedding.Length * sizeof(float));
            throw new CacheEntryTooLargeException(bytes, SqliteConstants.Limits.MaxValueBytes);
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask DeleteRecordsAsync(IReadOnlyList<StoreRecord> records, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(records);
        using SqliteConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);

        // One commit for the batch, so one wait for the disk.
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        using SqliteCommand command = Command(connection, SqliteConstants.Sql.Delete, _records);
        SqliteParameter scope = command.Parameters.Add(SqliteConstants.Parameters.Scope, SqliteType.Text);
        SqliteParameter key = command.Parameters.Add(SqliteConstants.Parameters.Key, SqliteType.Text);
        SqliteParameter id = command.Parameters.Add(SqliteConstants.Parameters.Id, SqliteType.Text);
        foreach (StoreRecord record in records)
        {
            (scope.Value, key.Value, id.Value) = (record.Scope, record.Key, record.EntryId);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    protected override async IAsyncEnumerable<StoreRecord> ListRecordsAsync(string? scope, bool withContent, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using SqliteConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        string sql = (withContent ? SqliteConstants.Sql.ListAll : SqliteConstants.Sql.ListAllWithoutContent)
            + (scope is null ? SqliteConstants.Sql.AfterRecord : SqliteConstants.Sql.AfterRecordInScope)
            + SqliteConstants.Sql.Page;

        // A lookup compares the records with each other, so it takes them from one moment, in one statement.
        int limit = withContent ? SqliteConstants.Limits.NoLimit : SqliteConstants.Limits.ListPage;
        (string Scope, string Key) last = (string.Empty, string.Empty);
        var page = new List<StoreRecord>();
        do
        {
            // A page is read to its end before any of it is returned: the caller deletes records while it reads the list, and an open
            // reader would lock the table against that when the connection string shares the cache.
            page.Clear();
            using (SqliteCommand command = Command(connection, sql, _records))
            {
                command.Parameters.AddWithValue(SqliteConstants.Parameters.Scope, scope ?? last.Scope);
                command.Parameters.AddWithValue(SqliteConstants.Parameters.AfterKey, last.Key);
                command.Parameters.AddWithValue(SqliteConstants.Parameters.Limit, limit);

                using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    page.Add(Record(reader, withContent));
                }
            }

            foreach (StoreRecord record in page)
            {
                last = (record.Scope, record.Key);
                yield return record;
            }
        }
        while (page.Count == limit);
    }

    /// <inheritdoc/>
    protected override async ValueTask<long> CountRecordsAsync(CancellationToken cancellationToken)
    {
        using SqliteConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        using SqliteCommand command = Command(connection, SqliteConstants.Sql.Count, _records);
        return (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    // SQLite compares table names without case, and cache names are case-sensitive: every character but a lower-case letter, a digit,
    // '_' and '-' is written as its code, which also keeps quotes out of the name.
    private static string Encode(string cacheName)
    {
        var name = new StringBuilder(cacheName.Length);
        foreach (char character in cacheName)
        {
            if (char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character is '_' or '-')
            {
                name.Append(character);
            }
            else
            {
                name.Append(SqliteConstants.Names.Escape).Append(((int)character).ToString(SqliteConstants.Names.EscapeFormat, CultureInfo.InvariantCulture));
            }
        }

        return name.ToString();
    }

    // The encoded name holds no quote character, so it needs no escaping here. The schema is named, or a temporary table of the same
    // name on a pooled connection would be used instead of the one in the file.
    private static string Quote(string table) => SqliteConstants.Names.Schema + SqliteConstants.Names.IdentifierQuote + table + SqliteConstants.Names.IdentifierQuote;

    private static SqliteCommand Command(SqliteConnection connection, string sql, string table)
    {
        SqliteCommand command = connection.CreateCommand();
        command.CommandText = Format(sql, table);
        return command;
    }

    private static string Format(string sql, string table) => string.Format(CultureInfo.InvariantCulture, sql, table);

    private static StoreRecord Record(SqliteDataReader reader, bool withContent)
    {
        string question = string.Empty;
        string response = string.Empty;
        string? sources = null;
        float[] embedding = [];
        if (withContent)
        {
            question = reader.GetString(8);
            response = reader.GetString(9);
            embedding = VectorOf(reader.GetFieldValue<byte[]>(10));
            sources = TextOrNull(reader, 11);
        }

        return new StoreRecord(reader.GetString(0), reader.GetString(1), reader.GetGuid(2), reader.GetInt64(3), question, response, ReadTags(reader.GetString(4)), embedding, reader.GetInt64(5))
        {
            Sources = sources,
            Tenant = TextOrNull(reader, 6),
            Details = TextOrNull(reader, 7),
        };
    }

    private static string? TextOrNull(SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetString(column);

    private static byte[] BytesOf(ReadOnlySpan<float> vector)
    {
        byte[] bytes = new byte[vector.Length * sizeof(float)];
        for (int i = 0; i < vector.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float)), vector[i]);
        }

        return bytes;
    }

    private static float[] VectorOf(ReadOnlySpan<byte> bytes)
    {
        float[] vector = new float[bytes.Length / sizeof(float)];
        for (int i = 0; i < vector.Length; i++)
        {
            vector[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes[(i * sizeof(float))..]);
        }

        return vector;
    }

    private static string WriteTags(IReadOnlyList<string> tags)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();
            foreach (string tag in tags)
            {
                json.WriteStringValue(tag);
            }

            json.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string[] ReadTags(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return [.. document.RootElement.EnumerateArray().Select(tag => tag.GetString()!)];
    }

    // A new or pooled connection that commits to disk.
    private async ValueTask<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = SqliteConstants.Sql.DurableCommits;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
