using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Abstractions.Stores;

/// <summary>
/// Template for a database-backed <see cref="ISemdisStore"/>. It implements the whole contract over a few operations of one
/// database: a provider derives from it, reads and writes <see cref="StoreRecord"/> and <see cref="StoreScopeState"/> values, and
/// leaves validation, expiry, scoring, invalidation and late writes to this class.
/// </summary>
/// <remarks>
/// <para>
/// For each scope the database holds one state, changed only by compare-and-swap, and at most one record per exact-match key. Each
/// record carries the scope version its writer read. An invalidation is one write of the state, so it is atomic and survives a
/// crash; the records it hides are deleted afterwards, and every read checks them against the state. A tenant that was removed has
/// such a state too, under <see cref="CacheScope.FingerprintOfTenant"/> in place of the scope fingerprint, when the provider <see cref="KeepsTenants"/>.
/// </para>
/// <para>
/// A provider keeps the states and records of each cache apart (<see cref="StoreCreationContext.CacheName"/>): every operation
/// below reads, writes, deletes, lists and counts the data of its own cache only. A scope fingerprint does not include the cache
/// name, so without this two caches would answer each other's questions.
/// </para>
/// <para>The database must give four guarantees. No transactions and no atomicity over several records are needed.</para>
/// <list type="number">
/// <item><description>A state read is linearizable: it sees every state write that completed before it began.</description></item>
/// <item><description>A compare-and-swap of one state, and a guarded upsert of one record, are each atomic.</description></item>
/// <item><description>Acknowledged writes are not lost, rolled back, expired or evicted. This and the first are what safety depends on.</description></item>
/// <item><description>A completed record write is visible to every later read and listing: removal by id finds its entry by listing, and the removal counts come from listing. The same holds for a search: one that lags behind misses answers, and can return one that was just replaced.</description></item>
/// </list>
/// <para>
/// A write with a version token is ordered at its version check: an invalidation that commits during the write and does not target
/// the entry does not reject it. A targeted entry is never readable.
/// </para>
/// </remarks>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public abstract partial class SemdisStoreBase : ISemdisStore
{
    private readonly StoreSettings _settings;
    private readonly TimeProvider _time;
    private readonly IQuestionNormalizer _normalizer;
    private readonly Lock _initializationGate = new();
    private Task? _initialization;

    /// <summary>Initializes a new instance of the <see cref="SemdisStoreBase"/> class.</summary>
    /// <param name="context">
    /// The cache the store is built for. This class uses its settings and its clock; a provider also keeps the data of each
    /// <see cref="StoreCreationContext.CacheName"/> apart.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    protected SemdisStoreBase(StoreCreationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _settings = context.Settings;
        _time = context.TimeProvider;
        _normalizer = new QuestionNormalizerFactory().Create(context.Settings.ExactMatch);
    }

    /// <inheritdoc/>
    public float SimilarityThreshold => _settings.SimilarityThreshold;

    /// <inheritdoc/>
    public async ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return new StoreStats(await CountRecordsAsync(cancellationToken).ConfigureAwait(false), EstimatedBytes: 0);
    }

    /// <inheritdoc/>
    public async ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (options?.ExpectedScopeVersion is not null)
        {
            throw new ArgumentException(AbstractionsConstants.Messages.StoreCannotReportStaleScope, nameof(options));
        }

        // Without a version token nothing rejects the entry, and an entry too large for the database throws.
        StoreResult result = await WriteAsync(scope, question, response, embedding, options, cancellationToken).ConfigureAwait(false);
        return result.Entry!;
    }

    /// <inheritdoc/>
    public async ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await WriteAsync(scope, question, response, embedding, options, cancellationToken).ConfigureAwait(false);
        }
        catch (CacheEntryTooLargeException exception)
        {
            return StoreResult.RejectedTooLarge(exception.EstimatedBytes);
        }
    }

    /// <inheritdoc/>
    public async ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        (StoreScopeState? ofScope, StoreScopeState? ofTenant) = await ReadStatesAsync(scope, cancellationToken).ConfigureAwait(false);

        // Both versions only rise, so the sum is the same only when neither moved.
        return Ledger.VersionOf(ofScope) + Ledger.VersionOf(ofTenant);
    }

    /// <summary>
    /// Checks the schema and the server, and creates what is missing. It runs before the first operation that needs the database,
    /// once however many calls wait for it. A failure is not remembered: the next operation runs it again.
    /// </summary>
    /// <param name="cancellationToken">A token that is never cancelled, so that one caller that gives up does not fail the others.</param>
    /// <returns>A task that completes when the store is ready.</returns>
    protected virtual ValueTask InitializeAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <summary>
    /// Reads the state of a scope, or of a tenant, whose fingerprint is then given as the scope. The read MUST be linearizable: it returns what the last <see cref="TryWriteStateAsync"/> that
    /// completed before this call wrote, or something newer. An older state can make an invalidated answer readable again.
    /// </summary>
    /// <param name="scope">The scope fingerprint.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The state, or <see langword="null"/> when the scope has none, which means it was never invalidated (version 0).</returns>
    protected abstract ValueTask<StoreScopeState?> ReadStateAsync(string scope, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the state of a scope, atomically, only if the stored version is <c>state.Version - 1</c>; a scope with no state counts
    /// as version 0.
    /// </summary>
    /// <param name="scope">The scope fingerprint.</param>
    /// <param name="state">The new state. Store <see cref="StoreScopeState.Data"/> unchanged.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>
    /// <see langword="true"/> only if the state was written. <see langword="false"/> means it was not written, or that this cannot be
    /// told (a lost or overtaken reply): the caller reads the state to find out.
    /// </returns>
    protected abstract ValueTask<bool> TryWriteStateAsync(string scope, StoreScopeState state, CancellationToken cancellationToken);

    /// <summary>Reads one record.</summary>
    /// <param name="scope">The scope fingerprint.</param>
    /// <param name="key">The exact-match key.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The record with its content, or <see langword="null"/>. It may be expired or invalidated.</returns>
    protected abstract ValueTask<StoreRecord?> ReadRecordAsync(string scope, string key, CancellationToken cancellationToken);

    /// <summary>
    /// Upserts the record of <see cref="StoreRecord.Scope"/> and <see cref="StoreRecord.Key"/>, atomically, UNLESS the stored record
    /// has a greater <see cref="StoreRecord.ScopeVersion"/>: then nothing changes. A record with an equal or a smaller version is
    /// replaced. The write must be visible to every later read and listing.
    /// </summary>
    /// <remarks>
    /// This class writes a record once. <see cref="StoreWriteOutcome.Superseded"/> says that a record with a greater version is
    /// stored under the key, and the write is over: nothing is written again, so it does not matter whether an earlier try inside
    /// the database driver was applied before the newer record replaced it.
    /// </remarks>
    /// <param name="record">The record.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>Whether the record was inserted, replaced one, or was superseded.</returns>
    /// <exception cref="CacheEntryTooLargeException">The record is over a hard item limit of the database. Nothing changed.</exception>
    protected abstract ValueTask<StoreWriteOutcome> WriteRecordAsync(StoreRecord record, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes each record only if the stored record of its <see cref="StoreRecord.Scope"/> and <see cref="StoreRecord.Key"/> still
    /// has its <see cref="StoreRecord.EntryId"/>. A record that is gone or has another id is left alone.
    /// </summary>
    /// <param name="records">The records, at most 100. Only their scope, key and entry id may be relied on.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the records are deleted.</returns>
    protected abstract ValueTask DeleteRecordsAsync(IReadOnlyList<StoreRecord> records, CancellationToken cancellationToken);

    /// <summary>
    /// Lists every record of one scope, or of the whole cache, following all pages, each record once. Expired and invalidated records
    /// are included. <see cref="ReadStateAsync"/> and <see cref="DeleteRecordsAsync"/> are called while the list is read, and a deleted
    /// record must not make the list leave out another one.
    /// The list includes every record whose write completed before this call began, so read it with strong consistency:
    /// removal by id finds its entry here, and an entry the list leaves out stays readable.
    /// </summary>
    /// <param name="scope">The scope fingerprint, or <see langword="null"/> for every scope of this cache.</param>
    /// <param name="withContent">
    /// Whether the content is needed. Without it, <see cref="StoreRecord.Question"/>, <see cref="StoreRecord.Response"/>,
    /// <see cref="StoreRecord.Sources"/> and <see cref="StoreRecord.Embedding"/> may be empty; every other member, the tags included, must be set.
    /// </param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The records.</returns>
    protected abstract IAsyncEnumerable<StoreRecord> ListRecordsAsync(string? scope, bool withContent, CancellationToken cancellationToken);

    /// <summary>Counts the records of the whole cache. The default lists them; override it with the database's own count.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number of records, expired and invalidated ones included.</returns>
    protected virtual async ValueTask<long> CountRecordsAsync(CancellationToken cancellationToken)
    {
        long count = 0;
        await foreach (StoreRecord _ in ListRecordsAsync(scope: null, withContent: false, cancellationToken).ConfigureAwait(false))
        {
            count++;
        }

        return count;
    }

    // The hash of the UTF-16 code units, so text of any length becomes a short name. The byte order is fixed (little-endian), because
    // the names are stored: another kind of machine must find the same marks. Every text here is well formed, so none is changed.
    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.Unicode.GetBytes(text)));

    private static void RequireWellFormed(string text, string paramName)
    {
        if (!CacheScope.IsWellFormedUtf16(text))
        {
            throw new ArgumentException(AbstractionsConstants.Messages.UnpairedSurrogate, paramName);
        }
    }

    private static CacheEntry EntryOf(CacheScope scope, StoreRecord record, CachedResponse response) => new(
        record.EntryId,
        scope,
        record.Question,
        response,
        record.Tags,
        record.ExpiresAt >= StoreRecord.NeverExpires ? null : DateTimeOffset.UnixEpoch.AddTicks(record.ExpiresAt * TimeSpan.TicksPerMicrosecond));

    // When the cache no longer keeps sources, an entry from before that is only its answer.
    private bool TryRestore(StoreRecord record, [NotNullWhen(true)] out CachedResponse? response)
    {
        if (_settings.KeepSources || record.Sources is null)
        {
            _ = CachedResponse.TryRestore(record.Response, record.Sources, out response);
        }
        else
        {
            response = record.Response.Length > 0 ? new CachedResponse(record.Response) : null;
        }

        response = response?.WithUsage(RecordDetails.Read(record).Usage);
        return response is not null;
    }

    // Microseconds since 1970 UTC, truncated.
    private static long Microseconds(DateTimeOffset time) => (time - DateTimeOffset.UnixEpoch).Ticks / TimeSpan.TicksPerMicrosecond;

    private long Now() => Microseconds(_time.GetUtcNow());

    // The exact-match mode is part of the key, so after a change of mode an old entry does not match under the new rules.
    private string KeyOf(string question)
    {
        ArgumentException.ThrowIfNullOrEmpty(question);
        RequireWellFormed(question, nameof(question));
        string key = _normalizer.GetStorageKey(question);
        return key.Length > 0
            ? Hash(((int)_settings.ExactMatch).ToString(CultureInfo.InvariantCulture) + AbstractionsConstants.Store.ModeSeparator + key)
            : throw new ArgumentException(AbstractionsConstants.Messages.QuestionOnlyWhiteSpace, nameof(question));
    }

    // Single-flight. The shared run takes no caller's token; each caller stops waiting on its own.
    private async ValueTask EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        Task initialization;
        lock (_initializationGate)
        {
            if (_initialization is null || _initialization.IsFaulted || _initialization.IsCanceled)
            {
                _initialization = Task.Run(async () => await InitializeAsync(CancellationToken.None).ConfigureAwait(false), CancellationToken.None);
            }

            initialization = _initialization;
        }

        if (!initialization.IsCompletedSuccessfully)
        {
            await initialization.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask<StoreResult> WriteAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        string key = KeyOf(question);
        ArgumentNullException.ThrowIfNull(response);
        response = _settings.KeepSources ? response : response.WithoutSources();
        RequireWellFormed(response.Text, nameof(response));
        options?.Validate(nameof(options));
        string[] tags = [.. (options?.Tags ?? []).Distinct(StringComparer.Ordinal)];
        foreach (string tag in tags)
        {
            RequireWellFormed(tag, nameof(options));
        }

        float[] vector = EmbeddingValidator.CreateNormalizedCopy(embedding.Span, scope.EmbeddingDimensions, nameof(embedding));
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        DateTimeOffset now = _time.GetUtcNow();
        long expiresAt = StoreRecord.NeverExpires;
        if ((options?.TimeToLive ?? _settings.TimeToLive) is { } timeToLive && timeToLive != Timeout.InfiniteTimeSpan)
        {
            // A time to live that reaches past the largest expiry means the same as no expiry.
            long from = Microseconds(now);
            expiresAt = from + Math.Min(timeToLive.Ticks / TimeSpan.TicksPerMicrosecond, StoreRecord.NeverExpires - from);
        }

        var record = new StoreRecord(scope.Fingerprint, key, Guid.CreateVersion7(now), ScopeVersion: 0, question, response.Text, tags, vector, expiresAt) { Sources = response.SerializeSources() };
        CacheEntry entry = EntryOf(scope, record, response);
        (StoreScopeState? ofScope, StoreScopeState? ofTenant) = await ReadStatesAsync(scope, cancellationToken).ConfigureAwait(false);
        long scopeVersion = Ledger.VersionOf(ofScope);
        long tenantVersion = Ledger.VersionOf(ofTenant);

        // Checked before the write: a rejected entry changes nothing.
        if (options?.ExpectedScopeVersion is { } expected && expected != scopeVersion + tenantVersion)
        {
            return StoreResult.RejectedStaleScope();
        }

        record = record with { ScopeVersion = scopeVersion };
        if (KeepsTenants)
        {
            record = record with
            {
                Tenant = CacheScope.FingerprintOfTenant(scope.TenantId),
                Details = new RecordDetails(tenantVersion, response.Usage).Write(),
            };
        }

        // Written once, and nothing is read after it: whatever invalidates this version later hides the record on every read.
        // A second write under a newer version could bring back an answer that was removed after the first one was applied.
        StoreWriteOutcome outcome = await WriteRecordAsync(record, cancellationToken).ConfigureAwait(false);
        return outcome switch
        {
            StoreWriteOutcome.Replaced => StoreResult.Replaced(entry),

            // A newer write is there. With a token this one is refused; without one it counts as written just before the newer one.
            StoreWriteOutcome.Superseded when options?.ExpectedScopeVersion is not null => StoreResult.RejectedStaleScope(),
            _ => StoreResult.Stored(entry),
        };
    }
}
