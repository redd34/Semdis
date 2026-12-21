using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Npgsql;
using NpgsqlTypes;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Storage.PostgreSql.Constants;
using Sql = Semdis.Storage.PostgreSql.Constants.PostgreSqlConstants.Sql;

namespace Semdis.Storage.PostgreSql;

/// <summary>
/// An <see cref="ISemdisStore"/> on PostgreSQL with pgvector. Each named cache has two tables in the configured schema:
/// <c>semdis_&lt;cache&gt;</c> holds the entries and <c>semdis_&lt;cache&gt;_versions</c> holds one never-deleted version counter per scope.
/// Every operation is one round trip (one statement, or one batch in an implicit transaction) on a connection borrowed from the
/// data source for that call only.
/// </summary>
/// <remarks>
/// Embeddings are stored at unit length and compared by inner product, which is their cosine similarity. Expiry is decided with
/// the clock from <see cref="StoreCreationContext.TimeProvider"/>, sent as a parameter, never with SQL <c>now()</c>. Errors from
/// the database (a lost connection, a missing privilege) surface as the exceptions Npgsql throws.
/// </remarks>
public class PgVectorStore : ISemdisStore
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly StoreSettings _settings;
    private readonly TimeProvider _time;
    private readonly int _dimensions;
    private readonly bool _createSchema;
    private readonly IQuestionNormalizer _normalizer;
    private readonly string _entriesTable;
    private readonly string _versionsTable;
    private readonly object[] _names;
    private volatile bool _schemaReady;

    /// <summary>Initializes a new instance of the <see cref="PgVectorStore"/> class for one named cache.</summary>
    /// <param name="dataSource">The data source. It is not disposed by the store.</param>
    /// <param name="context">The cache name, settings, embedder and clock.</param>
    /// <param name="options">The schema options, or <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentException">The cache name or schema name cannot name a PostgreSQL table.</exception>
    public PgVectorStore(NpgsqlDataSource dataSource, StoreCreationContext context, PgVectorStoreOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(context);
        options ??= new PgVectorStoreOptions();
        string table = PostgreSqlConstants.Names.TablePrefix
            + RequireIdentifier(context.CacheName, PostgreSqlConstants.Messages.CacheNameSubject, PostgreSqlConstants.Limits.MaxIdentifierLength - PostgreSqlConstants.Names.TablePrefix.Length - PostgreSqlConstants.Names.LongestSuffixLength);
        string schema = Quote(RequireIdentifier(options.Schema, PostgreSqlConstants.Messages.SchemaSubject, PostgreSqlConstants.Limits.MaxIdentifierLength));

        _dataSource = dataSource;
        _settings = context.Settings;
        _time = context.TimeProvider;
        _dimensions = context.Embedder.Dimensions;
        _createSchema = options.CreateSchema;
        _normalizer = new QuestionNormalizerFactory().Create(_settings.ExactMatch);
        _entriesTable = schema + PostgreSqlConstants.Names.Dot + Quote(table);
        _versionsTable = schema + PostgreSqlConstants.Names.Dot + Quote(table + PostgreSqlConstants.Names.VersionsSuffix);

        _names = [schema, _entriesTable, _versionsTable, table, _dimensions];
    }

    /// <inheritdoc/>
    public float SimilarityThreshold => _settings.SimilarityThreshold;

    /// <inheritdoc/>
    /// <remarks>The count is an exact <c>count(*)</c> of the cache's table, expired rows included, so it scans the table. The bytes are
    /// the table's disk size with its indexes and TOAST data (<c>pg_total_relation_size</c>), dead rows included.</remarks>
    public async ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        return await QueryAsync(Format(Sql.Stats), [Parameter(_entriesTable)], row => new StoreStats(row.GetInt64(0), row.GetInt64(1)), default, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (options?.ExpectedScopeVersion is not null)
        {
            throw new ArgumentException(PostgreSqlConstants.Messages.StoreCannotReportStaleScope, nameof(options));
        }

        // Without a version token and without size limits, nothing rejects the entry.
        return (await TryStoreAsync(scope, question, response, embedding, options, cancellationToken).ConfigureAwait(false)).Entry!;
    }

    /// <inheritdoc/>
    public async ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        byte[] key = KeyOf(question);
        ArgumentNullException.ThrowIfNull(response);
        options?.Validate(nameof(options));

        float[] vector = EmbeddingValidator.CreateNormalizedCopy(embedding.Span, scope.EmbeddingDimensions, nameof(embedding));
        DateTimeOffset now = Microseconds(_time.GetUtcNow());
        DateTimeOffset? expiresAt = ExpiresAt(now, options?.TimeToLive ?? _settings.TimeToLive);
        var entry = new CacheEntry(Guid.CreateVersion7(now), scope, question, response, options?.Tags, expiresAt); // the constructor drops duplicate tags
        long? expected = options?.ExpectedScopeVersion;
        NpgsqlParameter[] parameters =
        [
            Parameter(entry.Id),
            Parameter(scope.Fingerprint),
            Parameter(key),
            Parameter(question),
            Parameter(response.Text),
            Parameter(vector),
            Parameter(entry.Tags.ToArray()),
            new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = expiresAt is { } at ? (object)at : DBNull.Value },
            Parameter(now),
            .. expected is { } version ? [Parameter(version)] : Array.Empty<NpgsqlParameter>(),
        ];

        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);

        // The statement returns whether the row is new; no row means the version check failed and nothing was written.
        return await QueryAsync(
            expected is null ? Format(Sql.Store) : Format(Sql.StoreIfVersion),
            parameters,
            row => row.GetBoolean(0) ? StoreResult.Stored(entry) : StoreResult.Replaced(entry),
            StoreResult.RejectedStaleScope(),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        byte[] key = KeyOf(question);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        return await QueryAsync(
            Format(Sql.FindExact),
            [Parameter(scope.Fingerprint), Parameter(key), Parameter(Microseconds(_time.GetUtcNow()))],
            row => CacheLookupResult.ExactHit(ReadEntry(row, scope)),
            CacheLookupResult.Miss,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        float minimum = threshold ?? SimilarityThreshold;
        if (minimum is not (> 0f and <= 1f))
        {
            throw new ArgumentOutOfRangeException(nameof(threshold), minimum, PostgreSqlConstants.Messages.ThresholdOutOfRange);
        }

        float[] query = EmbeddingValidator.CreateNormalizedCopy(embedding.Span, scope.EmbeddingDimensions, nameof(embedding));
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        return await QueryAsync(
            Format(Sql.FindSimilar),
            [Parameter(scope.Fingerprint), Parameter(query), Parameter(Microseconds(_time.GetUtcNow()))],
            row =>
            {
                // HNSW is approximate: it may miss the best row, but the threshold is always checked on the score of the row it returns.
                float score = (float)row.GetDouble(5);
                score = score >= PostgreSqlConstants.Limits.RoundsToOne ? 1f : score;
                return score >= minimum ? CacheLookupResult.SemanticHit(ReadEntry(row, scope), score) : CacheLookupResult.Miss;
            },
            CacheLookupResult.Miss,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>A scope that was never invalidated has no version row, and its version is 0. The first invalidation makes it 1.</remarks>
    public async ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        return await QueryAsync(Format(Sql.ReadVersion), [Parameter(scope.Fingerprint)], row => row.GetInt64(0), 0L, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);

        // Lock the version row without moving it, then delete and bump only if a row went.
        return await InvalidateAsync(Format(Sql.LockVersion), scope, Format(Sql.RemoveEntry), [Parameter(scope.Fingerprint), Parameter(entryId)], cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        return await InvalidateAsync(Format(Sql.BumpVersion), scope, Format(Sql.RemoveScope), [Parameter(scope.Fingerprint)], cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrEmpty(tag);

        // The version moves even when nothing matched: a late write may still carry the tag.
        return await InvalidateAsync(Format(Sql.BumpVersion), scope, Format(Sql.RemoveByTag), [Parameter(scope.Fingerprint), Parameter(tag)], cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>Expired rows are never returned, but they stay on disk until this runs, so call it on a schedule.</remarks>
    public async ValueTask<int> CompactAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        return await ExecuteAsync([(Format(Sql.Compact), [Parameter(Microseconds(_time.GetUtcNow()))])], cancellationToken).ConfigureAwait(false);
    }

    // Puts the validated, quoted names and the vector length into a SQL template.
    private string Format(string sql) => string.Format(CultureInfo.InvariantCulture, sql, _names);

    private static NpgsqlParameter<T> Parameter<T>(T value) => new() { TypedValue = value };

    private static string Quote(string identifier) => PostgreSqlConstants.Names.Quote + identifier + PostgreSqlConstants.Names.Quote;

    // PostgreSQL keeps microseconds. Truncating here (toward the past) makes the value written, the value read back and the value compared agree.
    private static DateTimeOffset Microseconds(DateTimeOffset time) => time.AddTicks(-(time.UtcTicks % TimeSpan.TicksPerMicrosecond));

    // No time to live, or an infinite one, never expires. A time to live too large for the calendar is clamped to its end.
    private static DateTimeOffset? ExpiresAt(DateTimeOffset now, TimeSpan? timeToLive)
    {
        if (timeToLive is not { } ttl || ttl == Timeout.InfiniteTimeSpan)
        {
            return null;
        }

        return Microseconds(ttl < DateTimeOffset.MaxValue - now ? now + ttl : DateTimeOffset.MaxValue);
    }

    // Only ASCII letters, digits, '_' and '-', and short enough that PostgreSQL does not cut the name: the name is quoted, never escaped.
    private static string RequireIdentifier(string name, string subject, int maxLength)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Length is > 0 && name.Length <= maxLength && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')
            ? name
            : throw new ArgumentException(string.Format(CultureInfo.InvariantCulture, PostgreSqlConstants.Messages.InvalidIdentifier, subject, name, maxLength), nameof(name));
    }

    private static CacheEntry ReadEntry(NpgsqlDataReader row, CacheScope scope) => new(
        row.GetGuid(0),
        scope,
        row.GetString(1),
        new CachedResponse(row.GetString(2)),
        row.GetFieldValue<string[]>(3),
        row.IsDBNull(4) ? null : row.GetFieldValue<DateTimeOffset>(4));

    // The exact-match key is hashed, so a question of any length fits the unique btree index. The mode is part of it, so stores of
    // one cache with different exact-match modes never read each other's keys. The UTF-16 code units are hashed as they are.
    private byte[] KeyOf(string question)
    {
        ArgumentException.ThrowIfNullOrEmpty(question);
        string key = _normalizer.GetStorageKey(question);
        if (key.Length == 0)
        {
            throw new ArgumentException(PostgreSqlConstants.Messages.QuestionOnlyWhiteSpace, nameof(question));
        }

        string modeAndKey = ((int)_settings.ExactMatch).ToString(CultureInfo.InvariantCulture) + PostgreSqlConstants.Names.KeySeparator + key;
        return SHA256.HashData(MemoryMarshal.AsBytes(modeAndKey.AsSpan()));
    }

    // Lock (and maybe bump) the scope's version row, then delete, in one batch. The delete is a separate statement, so under READ COMMITTED
    // it takes its snapshot after the lock is held and sees every write that held the lock before it.
    private async ValueTask<int> InvalidateAsync(string versionSql, CacheScope scope, string deleteSql, NpgsqlParameter[] deleteParameters, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        return await ExecuteAsync([(versionSql, [Parameter(scope.Fingerprint)]), (deleteSql, deleteParameters)], cancellationToken).ConfigureAwait(false);
    }

    // Runs one statement and maps its first row, or returns empty when there is none. The connection goes back to the pool at the end.
    private async ValueTask<T> QueryAsync<T>(string sql, NpgsqlParameter[] parameters, Func<NpgsqlDataReader, T> read, T empty, CancellationToken cancellationToken)
    {
        NpgsqlCommand command = _dataSource.CreateCommand(sql);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddRange(parameters);
            NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? read(reader) : empty;
            }
        }
    }

    // Runs the statements as one batch: one round trip, in one implicit transaction. Returns the rows affected by the last statement.
    private async ValueTask<int> ExecuteAsync((string Sql, NpgsqlParameter[] Parameters)[] statements, CancellationToken cancellationToken)
    {
        NpgsqlBatch batch = _dataSource.CreateBatch();
        await using (batch.ConfigureAwait(false))
        {
            foreach ((string sql, NpgsqlParameter[] parameters) in statements)
            {
                var statement = new NpgsqlBatchCommand(sql);
                statement.Parameters.AddRange(parameters);
                batch.BatchCommands.Add(statement);
            }

            await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return batch.BatchCommands[^1].RecordsAffected;
        }
    }

    // Creates the tables on first use when enabled (under an advisory lock, so processes starting together do not race), then checks that
    // they exist and that the vector length matches the embedder. Concurrent first calls may each run it; it is idempotent. A failure is
    // not remembered, so the next call tries again.
    private async ValueTask EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_schemaReady)
        {
            return;
        }

        if (_createSchema)
        {
            string[] ddl =
            [
                Sql.LockSchema,
                Sql.CreateExtension,
                Format(Sql.CreateSchema),
                Format(Sql.CreateEntries),
                .. _dimensions <= PostgreSqlConstants.Limits.MaxHnswDimensions ? [Format(Sql.CreateVectorIndex)] : Array.Empty<string>(),
                Format(Sql.CreateTagIndex),
                Format(Sql.CreateExpiryIndex),
                Format(Sql.CreateVersions),
            ];
            await ExecuteAsync([.. ddl.Select(sql => (sql, Array.Empty<NpgsqlParameter>()))], cancellationToken).ConfigureAwait(false);
        }

        (int? stored, bool versionsExist) = await QueryAsync(
            PostgreSqlConstants.Sql.ReadSchema,
            [Parameter(_entriesTable), Parameter(_versionsTable)],
            row => (row.IsDBNull(0) ? (int?)null : row.GetInt32(0), row.GetBoolean(1)),
            default,
            cancellationToken).ConfigureAwait(false);
        if (stored is null || !versionsExist)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, PostgreSqlConstants.Messages.TablesMissing, _entriesTable, _versionsTable));
        }

        if (stored != _dimensions)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, PostgreSqlConstants.Messages.DimensionMismatch, _entriesTable, stored, _dimensions));
        }

        _schemaReady = true;
    }
}
