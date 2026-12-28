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
/// <c>semdis_&lt;cache&gt;</c> holds the entries and <c>semdis_&lt;cache&gt;$versions</c> holds one never-deleted version counter per scope,
/// and one per tenant that was removed.
/// Every operation but compaction and the removal of a tenant is one round trip (one statement, or one batch in an implicit transaction)
/// on a connection borrowed from the data source for that call only.
/// </summary>
/// <remarks>
/// Embeddings are stored at unit length and compared by inner product, which is their cosine similarity. Expiry is decided with
/// the clock from <see cref="StoreCreationContext.TimeProvider"/>, sent as a parameter, never with SQL <c>now()</c>. Errors from
/// the database (a lost connection, a missing privilege) surface as the exceptions Npgsql throws.
/// </remarks>
public partial class PgVectorStore : ISemdisStore
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly StoreSettings _settings;
    private readonly TimeProvider _time;
    private readonly int _dimensions;
    private readonly bool _createSchema;
    private readonly bool _useHnswIndex;
    private readonly IQuestionNormalizer _normalizer;
    private readonly string _entriesTable;
    private readonly string _versionsTable;
    private volatile object[] _names;
    private readonly string[] _indexes;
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
            + RequireIdentifier(context.CacheName, PostgreSqlConstants.Messages.CacheNameSubject, PostgreSqlConstants.Limits.MaxIdentifierLength - PostgreSqlConstants.Names.TablePrefix.Length - PostgreSqlConstants.Names.VersionsKeySuffix.Length);
        string schema = Quote(RequireIdentifier(options.Schema, PostgreSqlConstants.Messages.SchemaSubject, PostgreSqlConstants.Limits.MaxIdentifierLength));

        _dataSource = dataSource;
        _settings = context.Settings;
        _time = context.TimeProvider;
        _dimensions = context.Embedder.Dimensions;
        _createSchema = options.CreateSchema;

        // pgvector builds HNSW indexes on vector columns of at most 2,000 dimensions; wider tables have none.
        _useHnswIndex = options.UseHnswIndex && _dimensions <= PostgreSqlConstants.Limits.MaxHnswDimensions;
        _normalizer = new QuestionNormalizerFactory().Create(_settings.ExactMatch);
        _entriesTable = schema + PostgreSqlConstants.Names.Dot + Quote(table);
        _versionsTable = schema + PostgreSqlConstants.Names.Dot + Quote(table + PostgreSqlConstants.Names.VersionsSuffix);

        // Changed once the table is known to have the columns that were added later.
        _names = [schema, _entriesTable, _versionsTable, table, _dimensions, string.Empty, string.Empty, string.Empty, Sql.LateSources + Sql.NoUsage];
        _indexes =
        [
            .. new[]
            {
                PostgreSqlConstants.Names.PrimaryKeySuffix,
                PostgreSqlConstants.Names.UniqueKeySuffix,
                PostgreSqlConstants.Names.TagIndexSuffix,
                PostgreSqlConstants.Names.ExpiryIndexSuffix,
                PostgreSqlConstants.Names.VersionsKeySuffix,
            }.Select(suffix => schema + PostgreSqlConstants.Names.Dot + Quote(table + suffix)),
            .. _useHnswIndex ? [schema + PostgreSqlConstants.Names.Dot + Quote(table + PostgreSqlConstants.Names.VectorIndexSuffix)] : Array.Empty<string>(),
        ];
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
        return await QueryAsync([(Format(Sql.Stats), [Parameter(_entriesTable)])], row => new StoreStats(row.GetInt64(0), row.GetInt64(1)), default, cancellationToken).ConfigureAwait(false);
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
        response = _settings.KeepSources ? response : response.WithoutSources();
        options?.Validate(nameof(options));

        float[] vector = EmbeddingValidator.CreateNormalizedCopy(embedding.Span, scope.EmbeddingDimensions, nameof(embedding));
        DateTimeOffset now = Microseconds(_time.GetUtcNow());
        DateTimeOffset? expiresAt = ExpiresAt(now, options?.TimeToLive ?? _settings.TimeToLive);
        var entry = new CacheEntry(Guid.CreateVersion7(now), scope, question, response, options?.Tags, expiresAt); // the constructor drops duplicate tags
        string tenant = CacheScope.FingerprintOfTenant(scope.TenantId);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);

        // Always all of them; the statement uses those that the table has a column for. Sources and usage are null when there are none, so
        // those of the answer it replaces do not stay in the database.
        NpgsqlParameter[] parameters =
        [
            Parameter(entry.Id),
            Parameter(scope.Fingerprint),
            Parameter(key),
            Parameter(question),
            Parameter(response.Text),
            Parameter(vector),
            Parameter(entry.Tags.ToArray()),
            Optional(NpgsqlDbType.TimestampTz, expiresAt),
            Parameter(now),
            Optional(NpgsqlDbType.Text, WithOwner(entry.Id, entry.Response.SerializeSources())),
            Parameter(tenant),
            Optional(NpgsqlDbType.Text, WithOwner(entry.Id, entry.Response.Usage?.Serialize())),
        ];

        // The statement returns whether the row is new; no row means the version check failed and nothing was written.
        return await QueryAsync(
            options?.ExpectedScopeVersion is { } version
                ? [(Sql.ShareTenant, [Parameter(LockKeyOf(tenant))]), (Format(Sql.StoreIfVersion), [.. parameters, Parameter(version)])]
                : [(Format(Sql.Store), parameters)],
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
            [(Format(Sql.FindExact), [Parameter(scope.Fingerprint), Parameter(key), Parameter(Microseconds(_time.GetUtcNow()))])],
            row =>
            {
                CacheEntry? entry = ReadEntry(row, scope, sourcesAt: 5);
                return entry is not null && IsKeyOf(key, entry.Question) ? CacheLookupResult.ExactHit(entry) : CacheLookupResult.Miss;
            },
            CacheLookupResult.Miss,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>Exact within the scope, unless <see cref="PgVectorStoreOptions.UseHnswIndex"/> is on.</remarks>
    public async ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        (float[] query, float minimum) = CheckSearch(scope, embedding, threshold);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        NpgsqlParameter[] parameters = SearchParameters(scope, query);
        return await QueryAsync(
            _useHnswIndex ? [(Sql.IterativeScan, []), (Format(Sql.FindSimilarHnsw), parameters)] : [(Format(Sql.FindSimilar), parameters)],
            row => ReadSimilar(row, scope, minimum),
            CacheLookupResult.Miss,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>Exact within the scope, unless <see cref="PgVectorStoreOptions.UseHnswIndex"/> is on. It costs one query, whatever <paramref name="count"/> is.</remarks>
    public async ValueTask<IReadOnlyList<CacheLookupResult>> FindCandidatesAsync(CacheScope scope, ReadOnlyMemory<float> embedding, int count, float? threshold = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        (float[] query, float minimum) = CheckSearch(scope, embedding, threshold);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        NpgsqlParameter[] parameters = [.. SearchParameters(scope, query), Parameter(count)];
        List<CacheLookupResult> rows = await QueryRowsAsync(
            _useHnswIndex ? [(Sql.IterativeScan, []), (Format(Sql.FindCandidatesHnsw), parameters)] : [(Format(Sql.FindCandidates), parameters)],
            row => ReadSimilar(row, scope, minimum),
            cancellationToken).ConfigureAwait(false);
        return rows.FindAll(result => result.IsHit);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A scope that was never invalidated has no version row, and its version is 0. The first invalidation makes it 1. The number of times its
    /// tenant was removed is added to it.
    /// </remarks>
    public async ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        return await QueryAsync([(Format(Sql.ReadVersion), [Parameter(scope.Fingerprint), Parameter(CacheScope.FingerprintOfTenant(scope.TenantId))])], row => row.GetInt64(0), 0L, cancellationToken).ConfigureAwait(false);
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
    /// <remarks>Expired rows are never returned, but they stay on disk until this runs, so call it on a schedule. It deletes in batches
    /// of 1,000 rows and skips rows another session holds, so it never waits on an invalidation or another compaction.</remarks>
    public async ValueTask<int> CompactAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        DateTimeOffset now = Microseconds(_time.GetUtcNow());
        int total = 0;
        int deleted;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            deleted = await ExecuteAsync([(Format(Sql.Compact), [Parameter(now), Parameter(PostgreSqlConstants.Limits.CompactionBatch)])], cancellationToken).ConfigureAwait(false);
            total += deleted;
        }
        while (deleted == PostgreSqlConstants.Limits.CompactionBatch);

        return total;
    }

    private (float[] Query, float Minimum) CheckSearch(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold)
    {
        ArgumentNullException.ThrowIfNull(scope);
        float minimum = threshold ?? SimilarityThreshold;
        return minimum is > 0f and <= 1f
            ? (EmbeddingValidator.CreateNormalizedCopy(embedding.Span, scope.EmbeddingDimensions, nameof(embedding)), minimum)
            : throw new ArgumentOutOfRangeException(nameof(threshold), minimum, PostgreSqlConstants.Messages.ThresholdOutOfRange);
    }

    private NpgsqlParameter[] SearchParameters(CacheScope scope, float[] query) =>
        [Parameter(scope.Fingerprint), Parameter(query), Parameter(Microseconds(_time.GetUtcNow()))];

    // The threshold is always checked on the score of the returned row, so even an approximate search never gives a false hit.
    private CacheLookupResult ReadSimilar(NpgsqlDataReader row, CacheScope scope, float minimum)
    {
        float score = (float)row.GetDouble(5);
        score = score >= PostgreSqlConstants.Limits.RoundsToOne ? 1f : score;
        return score >= minimum && ReadEntry(row, scope, sourcesAt: 6) is { } entry ? CacheLookupResult.SemanticHit(entry, score) : CacheLookupResult.Miss;
    }

    // Puts the validated, quoted names and the vector length into a SQL template.
    private string Format(string sql) => string.Format(CultureInfo.InvariantCulture, sql, _names);

    private static NpgsqlParameter<T> Parameter<T>(T value) => new() { TypedValue = value };

    private static NpgsqlParameter Optional(NpgsqlDbType type, object? value) => new() { NpgsqlDbType = type, Value = value ?? DBNull.Value };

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

    // The usage is the column after the sources. Null when the entry cannot be returned: its sources cannot be read, or it is only a list of
    // sources and the cache keeps none any more.
    private CacheEntry? ReadEntry(NpgsqlDataReader row, CacheScope scope, int sourcesAt)
    {
        Guid id = row.GetGuid(0);
        string text = row.GetString(2);
        DateTimeOffset? expiresAt = row.IsDBNull(4) ? null : row.GetFieldValue<DateTimeOffset>(4);
        string? sources = null;
        if (!row.IsDBNull(sourcesAt) && !TryReadOwned(id, row.GetString(sourcesAt), out sources))
        {
            return null;
        }

        CachedResponse? response;
        if (_settings.KeepSources || sources is null)
        {
            _ = CachedResponse.TryRestore(text, sources, out response);
        }
        else
        {
            response = text.Length > 0 ? new CachedResponse(text) : null;
        }

        // An answer is still good when nobody can say what it cost.
        string? usage = null;
        _ = !row.IsDBNull(sourcesAt + 1) && TryReadOwned(id, row.GetString(sourcesAt + 1), out usage);
        response = response?.WithUsage(TokenUsage.Deserialize(usage));
        return response is null ? null : new CacheEntry(id, scope, row.GetString(1), response, row.GetFieldValue<string[]>(3), expiresAt);
    }

    // The sources and the usage are kept with the id of their entry. A writer that does not know their column, such as an older version of
    // the application, replaces the answer and its id but leaves the column, and the old text must not go with the new answer.
    private static string? WithOwner(Guid entryId, string? text) => text is null
        ? null
        : entryId.ToString(PostgreSqlConstants.Names.OwnerIdFormat) + PostgreSqlConstants.Names.OwnerIdSeparator + text;

    // False when the text is not one this store wrote. The text of another entry is read, and is none of this one's.
    private static bool TryReadOwned(Guid entryId, string stored, out string? text)
    {
        int separator = stored.IndexOf(PostgreSqlConstants.Names.OwnerIdSeparator, StringComparison.Ordinal);
        bool valid = Guid.TryParseExact(stored.AsSpan(0, Math.Max(separator, 0)), PostgreSqlConstants.Names.OwnerIdFormat, out Guid owner);
        text = valid && owner == entryId ? stored[(separator + 1)..] : null;
        return valid;
    }

    // The exact-match key is hashed, so a question of any length fits the unique btree index. The mode is part of it, so after a change
    // of ExactMatch an old row never gives a false exact hit. The UTF-16 code units are hashed as they are.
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

    // A row written before line breaks were part of the key holds the key of its question joined into one line, so a question
    // on one line could find a text on several lines. Such a row's question does not give the key that was asked for.
    private bool IsKeyOf(byte[] key, string question) =>
        !question.AsSpan().ContainsAny(PostgreSqlConstants.Names.LineBreaks) || KeyOf(question).AsSpan().SequenceEqual(key);

    // Lock (and maybe bump) the scope's version row, then delete, in one batch. The delete is a separate statement, so under READ COMMITTED
    // it takes its snapshot after the lock is held and sees every write that held the lock before it.
    private async ValueTask<int> InvalidateAsync(string versionSql, CacheScope scope, string deleteSql, NpgsqlParameter[] deleteParameters, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        return await ExecuteAsync([(versionSql, [Parameter(scope.Fingerprint)]), (deleteSql, deleteParameters)], cancellationToken).ConfigureAwait(false);
    }

    // Maps the one row of the last statement, or returns empty when it has none.
    private async ValueTask<T> QueryAsync<T>((string Sql, NpgsqlParameter[] Parameters)[] statements, Func<NpgsqlDataReader, T> read, T empty, CancellationToken cancellationToken) =>
        await QueryRowsAsync(statements, read, cancellationToken).ConfigureAwait(false) is [var row, ..] ? row : empty;

    // Runs the statements as one batch and maps the rows of the last one. Every statement before the last returns one result, which is
    // skipped. The connection goes back to the pool at the end.
    private async ValueTask<List<T>> QueryRowsAsync<T>((string Sql, NpgsqlParameter[] Parameters)[] statements, Func<NpgsqlDataReader, T> read, CancellationToken cancellationToken)
    {
        NpgsqlBatch batch = Batch(statements);
        await using (batch.ConfigureAwait(false))
        {
            NpgsqlDataReader reader = await batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                for (int skip = 1; skip < statements.Length; skip++)
                {
                    await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
                }

                var rows = new List<T>();
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    rows.Add(read(reader));
                }

                return rows;
            }
        }
    }

    // Runs the statements as one batch: one round trip, in one implicit transaction. Returns the rows affected by the last statement.
    private async ValueTask<int> ExecuteAsync((string Sql, NpgsqlParameter[] Parameters)[] statements, CancellationToken cancellationToken)
    {
        NpgsqlBatch batch = Batch(statements);
        await using (batch.ConfigureAwait(false))
        {
            await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return batch.BatchCommands[^1].RecordsAffected;
        }
    }

    private NpgsqlBatch Batch((string Sql, NpgsqlParameter[] Parameters)[] statements)
    {
        NpgsqlBatch batch = _dataSource.CreateBatch();
        foreach ((string sql, NpgsqlParameter[] parameters) in statements)
        {
            var statement = new NpgsqlBatchCommand(sql);
            statement.Parameters.AddRange(parameters);
            batch.BatchCommands.Add(statement);
        }

        return batch;
    }

    // Reads the schema without locks. Only when something is missing, and CreateSchema allows it, runs the DDL (under an advisory lock, so
    // processes starting together do not race) and reads again: a role with only row rights works once the schema exists, and a deploy
    // never queues DDL behind live writes. Concurrent first calls may each do this; it is idempotent. A failure is not remembered.
    private async ValueTask EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_schemaReady)
        {
            if (!_hasTenants)
            {
                _ = AddTenantsAsync(now: false);
            }

            return;
        }

        SchemaState state = await ReadSchemaAsync(cancellationToken).ConfigureAwait(false);
        if (!IsComplete(state) && _createSchema)
        {
            RequireIterativeScans(state);

            // When only the column is missing, nothing else runs: even CREATE INDEX IF NOT EXISTS waits for a lock on the table. The limit then
            // comes first, so that instances behind the one that waits for the table give up as well.
            string[] addSources = _settings.KeepSources && !state.HasSources ? [Sql.LimitLockWait, Format(Sql.AddSources)] : [];
            string[] vectorIndex = _useHnswIndex ? [Format(Sql.CreateVectorIndex)] : [];
            string[] ddl = IsComplete(state with { HasSources = true })
                ? [Sql.LimitLockWait, Sql.LockSchema, Format(Sql.AddSources)]
                : [
                    Sql.LockSchema,
                    Sql.CreateExtension,
                    Format(Sql.CreateSchema),
                    Format(Sql.CreateEntries),
                    .. vectorIndex,
                    Format(Sql.CreateTagIndex),
                    Format(Sql.CreateExpiryIndex),
                    Format(Sql.CreateVersions),

                    // Also for a table that did not exist a moment ago: an older version of the application may have just made it.
                    .. addSources,
                ];
            try
            {
                await ExecuteAsync([.. ddl.Select(sql => (sql, Array.Empty<NpgsqlParameter>()))], cancellationToken).ConfigureAwait(false);
            }
            catch (PostgresException exception) when (exception.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.DuplicateObject or PostgresErrorCodes.DuplicateTable or PostgresErrorCodes.DuplicateSchema)
            {
                // Another process created the objects first. The advisory lock made this batch wait for it, but a lock that is not on a
                // relation does not refresh this transaction's view of the catalog, so IF NOT EXISTS missed them. The read below sees them.
            }

            state = await ReadSchemaAsync(cancellationToken).ConfigureAwait(false);
        }

        RequireIterativeScans(state);
        if (_settings.KeepSources && state is { Dimensions: not null, HasSources: false })
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, PostgreSqlConstants.Messages.SourcesMissing, _entriesTable, Format(Sql.AddSources)));
        }

        if (!IsComplete(state))
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, PostgreSqlConstants.Messages.TablesMissing, _entriesTable, _versionsTable));
        }

        if (state.Dimensions != _dimensions)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, PostgreSqlConstants.Messages.DimensionMismatch, _entriesTable, state.Dimensions, _dimensions));
        }

        UseColumns(state);
        _schemaReady = true;
        if (!state.HasTenants)
        {
            _ = AddTenantsAsync(now: true);
        }
    }

    // From the next statement on, reads and writes the columns that the table has.
    private void UseColumns(SchemaState state)
    {
        _names =
        [
            .. _names[..5],
            (state.HasSources ? Sql.SourcesColumn : string.Empty) + (state.HasTenants ? Sql.TenantColumns : string.Empty),
            (state.HasSources ? Sql.SourcesValue : string.Empty) + (state.HasTenants ? Sql.TenantValues : string.Empty),
            (state.HasSources ? Sql.SourcesUpdate : string.Empty) + (state.HasTenants ? Sql.TenantUpdate : string.Empty),
            (state.HasSources ? Sql.SourcesColumn : Sql.LateSources) + (state.HasTenants ? Sql.UsageColumn : Sql.NoUsage),
        ];
        _hasTenants = state.HasTenants;
    }

    private ValueTask<SchemaState> ReadSchemaAsync(CancellationToken cancellationToken) => QueryAsync(
        [(Sql.ReadSchema, [Parameter(_entriesTable), Parameter(_versionsTable), Parameter(_indexes)])],
        row => new SchemaState(row.IsDBNull(0) ? null : row.GetInt32(0), row.GetBoolean(1), row.GetInt64(2), row.IsDBNull(3) ? null : row.GetString(3), row.GetBoolean(4), row.GetBoolean(5)),
        default,
        cancellationToken);

    private bool IsComplete(SchemaState state) => state.Dimensions is not null && state.HasVersions && state.ValidIndexes == _indexes.Length && state.PgVector is not null && (state.HasSources || !_settings.KeepSources);

    // pgvector before 0.8 has no iterative index scans, so a search filtered to a small scope of a large table can come back empty.
    private static void RequireIterativeScans(SchemaState state)
    {
        if (state.PgVector is { } version && Version.TryParse(version, out Version? installed) && installed < Version.Parse(PostgreSqlConstants.Limits.MinimumPgVector))
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, PostgreSqlConstants.Messages.PgVectorTooOld, version, PostgreSqlConstants.Limits.MinimumPgVector));
        }
    }

    // What the catalog says about the cache's schema: the entries table's vector length (null unless it is a table), whether the versions
    // table exists, how many of the expected indexes are valid, the pgvector version (null when the extension is missing),
    // and whether the entries table has the column for sources and those for tenants. The store works without the last ones, except for the
    // removal of a tenant.
    private readonly record struct SchemaState(int? Dimensions, bool HasVersions, long ValidIndexes, string? PgVector, bool HasSources, bool HasTenants);
}
