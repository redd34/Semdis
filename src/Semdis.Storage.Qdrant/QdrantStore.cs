using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf.Collections;
using Grpc.Core;
using Qdrant.Client;
using Qdrant.Client.Grpc;
using Semdis.Abstractions.Stores;
using Semdis.Storage.Qdrant.Constants;
using static Qdrant.Client.Grpc.Conditions;
using Range = Qdrant.Client.Grpc.Range;

namespace Semdis.Storage.Qdrant;

/// <summary>
/// A semantic cache store on Qdrant 1.16 or later. Each cache has a collection of entries and a collection of scope states. Lookups
/// by similarity are exact within the scope, so their cost grows with the number of entries in it.
/// </summary>
/// <remarks>
/// <para>
/// Writes wait until they are applied and use strong ordering, and reads ask for majority consistency. The store raises the write
/// consistency factor of its collections to their replication factor (see <see cref="QdrantStoreOptions.CreateCollections"/>).
/// Collections with more than one replica are refused unless <see cref="QdrantStoreOptions.AllowReplication"/> is set. The store is
/// tested on a single node only.
/// </para>
/// <para>
/// An entry must fit in one reply. A gRPC client takes at most 4 MB, as sent, unless it is set up to take more; a larger entry can be
/// stored but not read.
/// </para>
/// <para>
/// A cache name holds ASCII letters, digits, '_' and '-', and with the collection prefix at most 249 characters. Use names that
/// differ in more than case: a server whose storage ignores case, such as a Docker bind mount on macOS, cannot create both.
/// </para>
/// <para>
/// Strict mode, where it is on, must allow exact search, a query limit of at least 256 and at least 200 filter conditions.
/// </para>
/// <para>
/// Durability over a power loss has not been verified. A server that lost its last writes would also lose the invalidations among them.
/// </para>
/// </remarks>
[Experimental(QdrantConstants.ExperimentalId)]
public partial class QdrantStore : SemdisStoreBase
{
    private static readonly ReadConsistency s_majority = new() { Type = ReadConsistencyType.Majority };

    private readonly QdrantClient _client;
    private readonly string _records;
    private readonly string _states;
    private readonly ulong _dimensions;
    private readonly bool _createCollections;
    private readonly bool _allowReplication;
    private uint _maxQueryLimit = QdrantConstants.Limits.MaxQueryLimit;

    /// <summary>Initializes a new instance of the <see cref="QdrantStore"/> class.</summary>
    /// <param name="client">The client to call Qdrant with. The store never disposes it.</param>
    /// <param name="context">The cache the store is built for.</param>
    /// <param name="options">The collection options, or <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="client"/> or <paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The cache name or the collection prefix cannot be part of a collection name.</exception>
    public QdrantStore(QdrantClient client, StoreCreationContext context, QdrantStoreOptions? options = null)
        : base(context)
    {
        ArgumentNullException.ThrowIfNull(client);
        options ??= new QdrantStoreOptions();
        _client = client;
        _createCollections = options.CreateCollections;
        _allowReplication = options.AllowReplication;
        _dimensions = (ulong)context.Embedder.Dimensions;

        int longest = QdrantConstants.Limits.MaxCollectionNameLength - QdrantConstants.Names.StateSuffix.Length;
        string prefix = RequireName(options.CollectionPrefix, QdrantConstants.Messages.CollectionPrefixSubject, minLength: 0, longest - 1, nameof(options));
        _records = prefix + RequireName(context.CacheName, QdrantConstants.Messages.CacheNameSubject, minLength: 1, longest - prefix.Length, nameof(context));
        _states = _records + QdrantConstants.Names.StateSuffix;
    }

    /// <inheritdoc/>
    protected override bool KeepsTenants => true;

    /// <inheritdoc/>
    protected override async ValueTask<StoreScopeState?> ReadStateAsync(string scope, CancellationToken cancellationToken)
        => await RetrieveAsync(_states, StateId(scope), withPayload: true, withVectors: false, cancellationToken).ConfigureAwait(false) is { } point
            ? new StoreScopeState(point.Payload[QdrantConstants.Names.StateVersion].IntegerValue, point.Payload[QdrantConstants.Names.StateData].StringValue)
            : null;

    /// <inheritdoc/>
    protected override async ValueTask<bool> TryWriteStateAsync(string scope, StoreScopeState state, CancellationToken cancellationToken)
    {
        Guid id = StateId(scope);
        long previous = state.Version - 1;

        // The update filter only restricts the update of an existing point: a missing one is inserted whatever it says. So a state
        // is inserted only as version 1. States are never deleted, so this check cannot race.
        RetrievedPoint? stored = await RetrieveAsync(_states, id, withPayload: true, withVectors: false, cancellationToken).ConfigureAwait(false);
        if ((stored?.Payload[QdrantConstants.Names.StateVersion].IntegerValue ?? 0) != previous)
        {
            return false;
        }

        // For version 1 the filter is "version 0", which no stored state has, so it never replaces one written since the read.
        string write = Guid.NewGuid().ToString();
        var point = new PointStruct
        {
            Id = id,
            Vectors = new float[QdrantConstants.Limits.StateDimensions],
            Payload =
            {
                [QdrantConstants.Names.StateVersion] = state.Version,
                [QdrantConstants.Names.StateData] = state.Data,
                [QdrantConstants.Names.StateWrite] = write,
            },
        };
        UpdateResult result = await UpsertIfAsync(_states, point, Match(QdrantConstants.Names.StateVersion, previous), cancellationToken).ConfigureAwait(false);

        // A rejected update is reported like an applied one, so only the stored point tells which it was.
        return result.Status == UpdateStatus.Completed
            && await RetrieveAsync(_states, id, withPayload: true, withVectors: false, cancellationToken).ConfigureAwait(false) is { } written
            && string.Equals(written.Payload[QdrantConstants.Names.StateWrite].StringValue, write, StringComparison.Ordinal);
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreRecord?> ReadRecordAsync(string scope, string key, CancellationToken cancellationToken)
        => await RetrieveAsync(_records, RecordId(scope, key), withPayload: true, withVectors: true, cancellationToken).ConfigureAwait(false) is { } point
            ? RecordOf(point.Payload, point.Vectors)
            : null;

    /// <inheritdoc/>
    protected override async ValueTask<StoreWriteOutcome> WriteRecordAsync(StoreRecord record, CancellationToken cancellationToken)
    {
        Guid id = RecordId(record.Scope, record.Key);
        bool existed = await RetrieveAsync(_records, id, withPayload: false, withVectors: false, cancellationToken).ConfigureAwait(false) is not null;
        var point = new PointStruct
        {
            Id = id,
            Vectors = record.Embedding.ToArray(),
            Payload =
            {
                [QdrantConstants.Names.Scope] = record.Scope,
                [QdrantConstants.Names.Key] = record.Key,
                [QdrantConstants.Names.EntryId] = record.EntryId.ToString(QdrantConstants.Names.EntryIdFormat),
                [QdrantConstants.Names.ScopeVersion] = record.ScopeVersion,
                [QdrantConstants.Names.ExpiresAt] = record.ExpiresAt,
                [QdrantConstants.Names.Tags] = record.Tags.ToArray(),
                [QdrantConstants.Names.Question] = record.Question,
                [QdrantConstants.Names.Response] = record.Response,
            },
        };
        if (record.Sources is not null)
        {
            point.Payload[QdrantConstants.Names.Sources] = record.Sources;
        }

        if (record.Tenant is not null)
        {
            point.Payload[QdrantConstants.Names.Tenant] = record.Tenant;
        }

        if (record.Details is not null)
        {
            point.Payload[QdrantConstants.Names.Details] = record.Details;
        }

        // Replaces the stored record unless it was written under a greater scope version.
        Condition notNewer = Range(QdrantConstants.Names.ScopeVersion, new Range { Lte = record.ScopeVersion });
        Require(await UpsertIfAsync(_records, point, notNewer, cancellationToken).ConfigureAwait(false));

        // A rejected update is reported like an applied one. A record that is gone by now was removed, not superseded.
        RetrievedPoint? stored = await RetrieveAsync(_records, id, withPayload: true, withVectors: false, cancellationToken).ConfigureAwait(false);
        if (stored?.Payload[QdrantConstants.Names.ScopeVersion].IntegerValue > record.ScopeVersion)
        {
            return StoreWriteOutcome.Superseded;
        }

        return existed ? StoreWriteOutcome.Replaced : StoreWriteOutcome.Inserted;
    }

    /// <inheritdoc/>
    protected override async ValueTask DeleteRecordsAsync(IReadOnlyList<StoreRecord> records, CancellationToken cancellationToken)
    {
        // One request: each point is deleted only while it still holds the entry that is named.
        var filter = new Filter();
        foreach (StoreRecord record in records)
        {
            var same = new Filter();
            same.Must.Add(HasId(RecordId(record.Scope, record.Key)));
            same.Must.Add(MatchKeyword(QdrantConstants.Names.EntryId, record.EntryId.ToString(QdrantConstants.Names.EntryIdFormat)));
            filter.Should.Add(Filter(same));
        }

        // A filter without conditions would match every point.
        if (records.Count > 0)
        {
            Require(await CallAsync(
                _client.DeleteAsync(_records, filter, wait: true, ordering: WriteOrderingType.Strong, cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(false));
        }
    }

    /// <inheritdoc/>
    protected override async IAsyncEnumerable<StoreRecord> ListRecordsAsync(string? scope, bool withContent, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Filter? filter = scope is null ? null : (Filter)MatchKeyword(QdrantConstants.Names.Scope, scope);
        WithPayloadSelector payload = withContent
            ? new WithPayloadSelector { Enable = false }
            : new WithPayloadSelector { Exclude = new PayloadExcludeSelector { Fields = { QdrantConstants.Names.Question, QdrantConstants.Names.Response, QdrantConstants.Names.Sources } } };
        PointId? offset = null;
        do
        {
            ScrollResponse page = await CallAsync(
                _client.ScrollAsync(
                    _records,
                    filter,
                    QdrantConstants.Limits.ScrollPage,
                    offset,
                    payload,
                    vectorsSelector: false,
                    readConsistency: s_majority,
                    cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(false);
            IEnumerable<StoreRecord> records = withContent
                ? await ReadContentAsync(page.Result.Select(point => point.Id), cancellationToken).ConfigureAwait(false)
                : page.Result.Select(point => RecordOf(point.Payload, vectors: null));
            foreach (StoreRecord record in records)
            {
                yield return record;
            }

            offset = page.NextPageOffset;
        }
        while (offset is not null);
    }

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<StoreRecord>> SearchRecordsAsync(
        string scope, ReadOnlyMemory<float> embedding, long minScopeVersion, long now, int limit, CancellationToken cancellationToken)
    {
        // The base asks for more when the nearest records are hidden. Past the limit of one query, listing the scope finds them all.
        if ((uint)limit > _maxQueryLimit)
        {
            return await base.SearchRecordsAsync(scope, embedding, minScopeVersion, now, limit, cancellationToken).ConfigureAwait(false);
        }

        var filter = new Filter
        {
            Must =
            {
                MatchKeyword(QdrantConstants.Names.Scope, scope),
                Range(QdrantConstants.Names.ScopeVersion, new Range { Gte = minScopeVersion }),
                Range(QdrantConstants.Names.ExpiresAt, new Range { Gt = now }),
            },
        };

        // The one nearest record comes with its content. Several come with their entry ids, and are read one by one after the search.
        bool withContent = limit == 1;
        WithPayloadSelector payload = withContent
            ? new WithPayloadSelector { Enable = true }
            : new WithPayloadSelector { Include = new PayloadIncludeSelector { Fields = { QdrantConstants.Names.EntryId } } };

        // Exact: an approximate search with a filter can miss a stored answer.
        IReadOnlyList<ScoredPoint> found = await CallAsync(
            _client.QueryAsync(
                _records,
                query: embedding.ToArray(),
                filter: filter,
                searchParams: new SearchParams { Exact = true },
                limit: (ulong)limit,
                payloadSelector: payload,
                vectorsSelector: withContent,
                readConsistency: s_majority,
                cancellationToken: cancellationToken),
            cancellationToken).ConfigureAwait(false);
        if (withContent)
        {
            return [.. found.Select(point => RecordOf(point.Payload, point.Vectors))];
        }

        // A record that was deleted or replaced since the search leaves room for one the search did not return, so then list them all.
        IReadOnlyList<StoreRecord> records = await ReadContentAsync(found.Select(point => point.Id), cancellationToken).ConfigureAwait(false);
        return records.Select(record => record.EntryId).SequenceEqual(found.Select(point => EntryIdOf(point.Payload)))
            ? records
            : await base.SearchRecordsAsync(scope, embedding, minScopeVersion, now, limit, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    protected override async ValueTask<long> CountRecordsAsync(CancellationToken cancellationToken)
        => (long)await CallAsync(
            _client.CountAsync(_records, exact: true, readConsistency: s_majority, cancellationToken: cancellationToken),
            cancellationToken).ConfigureAwait(false);

    private static StoreRecord RecordOf(MapField<string, Value> payload, VectorsOutput? vectors) => new(
        payload[QdrantConstants.Names.Scope].StringValue,
        payload[QdrantConstants.Names.Key].StringValue,
        EntryIdOf(payload),
        payload[QdrantConstants.Names.ScopeVersion].IntegerValue,
        payload.TryGetValue(QdrantConstants.Names.Question, out Value? question) ? question.StringValue : string.Empty,
        payload.TryGetValue(QdrantConstants.Names.Response, out Value? response) ? response.StringValue : string.Empty,
        [.. payload[QdrantConstants.Names.Tags].ListValue.Values.Select(tag => tag.StringValue)],
        vectors is null ? default : vectors.Vector.GetDenseVector()!.Data.ToArray(),
        payload[QdrantConstants.Names.ExpiresAt].IntegerValue)
    {
        Sources = payload.TryGetValue(QdrantConstants.Names.Sources, out Value? sources) ? sources.StringValue : null,
        Tenant = payload.TryGetValue(QdrantConstants.Names.Tenant, out Value? tenant) ? tenant.StringValue : null,
        Details = payload.TryGetValue(QdrantConstants.Names.Details, out Value? details) ? details.StringValue : null,
    };

    private static Guid EntryIdOf(MapField<string, Value> payload) => Guid.Parse(payload[QdrantConstants.Names.EntryId].StringValue, CultureInfo.InvariantCulture);

    private static Guid PointIdOf(string text)
        => new(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, QdrantConstants.Limits.PointIdBytes), bigEndian: true);

    private static Guid StateId(string scope) => PointIdOf(scope);

    private static Guid RecordId(string scope, string key) => PointIdOf(scope + QdrantConstants.Names.IdSeparator + key);

    private static string RequireName(string name, string subject, int minLength, int maxLength, string paramName)
        => name is not null && name.Length >= minLength && name.Length <= maxLength && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')
            ? name
            : throw new ArgumentException(string.Format(CultureInfo.InvariantCulture, QdrantConstants.Messages.InvalidName, subject, name, maxLength), paramName);

    private static void Require(UpdateResult result)
    {
        if (result.Status != UpdateStatus.Completed)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, QdrantConstants.Messages.WriteNotApplied, result.Status));
        }
    }

    // gRPC reports a cancelled call as its own exception; callers of a store expect OperationCanceledException.
    private static async Task<T> CallAsync<T>(Task<T> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call.ConfigureAwait(false);
        }
        catch (RpcException exception) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(exception.Message, exception, cancellationToken);
        }
    }

    // The records of these points, in the same order. One that was deleted meanwhile is left out.
    private async Task<IReadOnlyList<StoreRecord>> ReadContentAsync(IEnumerable<PointId> ids, CancellationToken cancellationToken)
    {
        var records = new List<StoreRecord>();
        foreach (PointId[] some in ids.Chunk(QdrantConstants.Limits.ContentParallelism))
        {
            RetrievedPoint?[] points = await Task.WhenAll(some.Select(id =>
                RetrieveAsync(_records, Guid.Parse(id.Uuid, CultureInfo.InvariantCulture), withPayload: true, withVectors: true, cancellationToken))).ConfigureAwait(false);
            records.AddRange(points.OfType<RetrievedPoint>().Select(point => RecordOf(point.Payload, point.Vectors)));
        }

        return records;
    }

    private async Task<RetrievedPoint?> RetrieveAsync(string collection, Guid id, bool withPayload, bool withVectors, CancellationToken cancellationToken)
    {
        IReadOnlyList<RetrievedPoint> points = await CallAsync(
            _client.RetrieveAsync(collection, id, withPayload, withVectors, s_majority, cancellationToken: cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return points.Count == 0 ? null : points[0];
    }

    private Task<UpdateResult> UpsertIfAsync(string collection, PointStruct point, Condition condition, CancellationToken cancellationToken)
        => CallAsync(
            _client.UpsertAsync(collection, [point], updateFilter: condition, wait: true, ordering: WriteOrderingType.Strong, cancellationToken: cancellationToken),
            cancellationToken);
}
