using System.Buffers;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Azure.Cosmos;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Stores;
using Semdis.Storage.CosmosDb.Constants;

namespace Semdis.Storage.CosmosDb;

/// <summary>
/// A <see cref="SemdisStoreBase"/> on Azure Cosmos DB for NoSQL. Each cache has its own container, partitioned by scope. The account
/// needs one write region, and strong consistency or bounded staleness in one region (see
/// <see cref="CosmosDbStoreOptions.AllowWeakConsistency"/>). Lookups compare every entry of their scope, so they are exact. The store
/// never disposes the client.
/// </summary>
/// <remarks>
/// <para>Limits of Cosmos DB that apply to the store:</para>
/// <list type="bullet">
/// <item><description>An item, so an entry with its vector, is at most 2 MB. A larger one is rejected.</description></item>
/// <item><description>A scope is one logical partition, which holds at most 20 GB.</description></item>
/// <item><description>The store creates a container without a throughput setting, so it gets the account's default. Create the
/// container yourself to choose it.</description></item>
/// </list>
/// <para>
/// Request units grow with use: a semantic lookup compares every entry of its scope, a hit also reads the scope's state, and
/// statistics and compaction query every partition.
/// </para>
/// </remarks>
[Experimental(CosmosDbConstants.ExperimentalId)]
public class CosmosDbStore : SemdisStoreBase
{
    private static readonly JsonWriterOptions s_json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly CosmosClient _client;
    private readonly Container _container;
    private readonly string _databaseId;
    private readonly int _dimensions;
    private readonly bool _createIfNotExists;
    private readonly bool _allowWeakConsistency;

    /// <summary>Initializes a new instance of the <see cref="CosmosDbStore"/> class. It does not call the database.</summary>
    /// <param name="client">The client.</param>
    /// <param name="context">The cache the store is built for.</param>
    /// <param name="options">The container options, or <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="client"/> or <paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The database or container name is not one Cosmos DB takes, or the embedder makes more than 4096 dimensions.
    /// </exception>
    public CosmosDbStore(CosmosClient client, StoreCreationContext context, CosmosDbStoreOptions? options = null)
        : base(context)
    {
        ArgumentNullException.ThrowIfNull(client);
        options ??= new CosmosDbStoreOptions();
        _client = client;
        _databaseId = RequireName(options.DatabaseId, nameof(options));
        string containerId = RequireName(options.ContainerPrefix + context.CacheName, nameof(context));
        _dimensions = context.Embedder.Dimensions;
        if (_dimensions > CosmosDbConstants.Limits.MaxDimensions)
        {
            throw new ArgumentException(
                string.Format(CultureInfo.InvariantCulture, CosmosDbConstants.Messages.TooManyDimensions, _dimensions, CosmosDbConstants.Limits.MaxDimensions),
                nameof(context));
        }

        _createIfNotExists = options.CreateIfNotExists;
        _allowWeakConsistency = options.AllowWeakConsistency;
        _container = client.GetContainer(_databaseId, containerId);
    }

    /// <inheritdoc/>
    protected override bool KeepsTenants => true;

    /// <inheritdoc/>
    protected override async ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        AccountProperties account = await _client.ReadAccountAsync().ConfigureAwait(false);
        RequireConsistency(
            account.Consistency.DefaultConsistencyLevel,
            _client.ClientOptions.ConsistencyLevel,
            _client.ClientOptions.ReadConsistencyStrategy,
            account.WritableRegions.Count(),
            account.ReadableRegions.Count(),
            _allowWeakConsistency);

        if (_createIfNotExists)
        {
            await CreateContainerAsync(cancellationToken).ConfigureAwait(false);
        }

        ContainerProperties properties;
        try
        {
            properties = (await _container.ReadContainerAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Resource;
        }
        catch (CosmosException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException(
                string.Format(CultureInfo.InvariantCulture, CosmosDbConstants.Messages.ContainerMissing, _databaseId, _container.Id), exception);
        }

        RequireContainer(properties, _dimensions);
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreScopeState?> ReadStateAsync(string scope, CancellationToken cancellationToken)
    {
        using ResponseMessage response = await _container
            .ReadItemStreamAsync(CosmosDbConstants.Documents.StateId, new PartitionKey(scope), cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        if (IsAbsent(response))
        {
            return null;
        }

        using JsonDocument document = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        JsonElement root = document.RootElement;
        return new StoreScopeState(
            Number(root.GetProperty(CosmosDbConstants.Documents.Version)),
            root.GetProperty(CosmosDbConstants.Documents.Data).GetString()!);
    }

    /// <inheritdoc/>
    protected override async ValueTask<bool> TryWriteStateAsync(string scope, StoreScopeState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        byte[] bytes = Object(json =>
        {
            json.WriteString(CosmosDbConstants.Documents.Id, CosmosDbConstants.Documents.StateId);
            json.WriteString(CosmosDbConstants.Documents.PartitionKey, scope);
            json.WriteNumber(CosmosDbConstants.Documents.Version, state.Version);
            json.WriteString(CosmosDbConstants.Documents.Data, state.Data);
        });
        using var document = new MemoryStream(bytes, writable: false);

        // Version 1 needs no state at all; every later one needs the version before it, which is never true without a state.
        if (state.Version == 1)
        {
            using ResponseMessage created = await _container.CreateItemStreamAsync(document, new PartitionKey(scope), cancellationToken: cancellationToken).ConfigureAwait(false);
            if (created.StatusCode == HttpStatusCode.Conflict)
            {
                return false;
            }

            created.EnsureSuccessStatusCode();
            return true;
        }

        HttpStatusCode status = await ExecuteIfAsync(
            scope,
            CosmosDbConstants.Documents.StateId,
            string.Format(CultureInfo.InvariantCulture, CosmosDbConstants.Queries.HasVersion, state.Version - 1),
            document,
            cancellationToken).ConfigureAwait(false);
        return status is not (HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed);
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreRecord?> ReadRecordAsync(string scope, string key, CancellationToken cancellationToken)
    {
        using ResponseMessage response = await _container.ReadItemStreamAsync(key, new PartitionKey(scope), cancellationToken: cancellationToken).ConfigureAwait(false);
        if (IsAbsent(response))
        {
            return null;
        }

        using JsonDocument document = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        return Record(document.RootElement, withContent: true);
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreWriteOutcome> WriteRecordAsync(StoreRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var partition = new PartitionKey(record.Scope);
        byte[] bytes = Object(json => Write(json, record));
        string condition = string.Format(CultureInfo.InvariantCulture, CosmosDbConstants.Queries.HasNoNewerScopeVersion, record.ScopeVersion);

        // Create; over a stored record, replace on a condition the server tests. Neither depends on what other writers do in
        // between, so however many write one question at once, none has to win a race against the others.
        for (int attempt = 0; attempt < CosmosDbConstants.Limits.MaxWriteAttempts; attempt++)
        {
            using (var content = new MemoryStream(bytes, writable: false))
            {
                using ResponseMessage created = await _container.CreateItemStreamAsync(content, partition, cancellationToken: cancellationToken).ConfigureAwait(false);
                if (created.IsSuccessStatusCode)
                {
                    return StoreWriteOutcome.Inserted;
                }

                if (created.StatusCode == HttpStatusCode.RequestEntityTooLarge)
                {
                    throw new CacheEntryTooLargeException(bytes.Length, CosmosDbConstants.Limits.MaxItemBytes);
                }

                if (created.StatusCode != HttpStatusCode.Conflict)
                {
                    created.EnsureSuccessStatusCode();
                }
            }

            using var replacement = new MemoryStream(bytes, writable: false);
            HttpStatusCode status;
            try
            {
                status = await ExecuteIfAsync(record.Scope, record.Key, condition, replacement, cancellationToken).ConfigureAwait(false);
            }
            catch (CosmosException exception) when (exception.StatusCode == HttpStatusCode.RequestEntityTooLarge)
            {
                throw new CacheEntryTooLargeException(bytes.Length, CosmosDbConstants.Limits.MaxItemBytes);
            }

            if (status == HttpStatusCode.PreconditionFailed)
            {
                return StoreWriteOutcome.Superseded;
            }

            // Not found: the record was deleted after the create met it.
            if (status != HttpStatusCode.NotFound)
            {
                return StoreWriteOutcome.Replaced;
            }
        }

        throw new InvalidOperationException(
            string.Format(CultureInfo.InvariantCulture, CosmosDbConstants.Messages.WriteNotApplied, CosmosDbConstants.Limits.MaxWriteAttempts));
    }

    /// <inheritdoc/>
    protected override async ValueTask DeleteRecordsAsync(IReadOnlyList<StoreRecord> records, CancellationToken cancellationToken)
    {
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = CosmosDbConstants.Limits.DeleteParallelism, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(records, parallel, DeleteAsync).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    protected override async IAsyncEnumerable<StoreRecord> ListRecordsAsync(string? scope, bool withContent, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var query = new QueryDefinition(withContent ? CosmosDbConstants.Queries.ListWithContent : CosmosDbConstants.Queries.List);
        await foreach (JsonElement result in QueryAsync(query, scope, cancellationToken).ConfigureAwait(false))
        {
            yield return Record(result, withContent);
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<StoreRecord>> SearchRecordsAsync(
        string scope, ReadOnlyMemory<float> embedding, long minScopeVersion, long now, int limit, CancellationToken cancellationToken)
    {
        // Written here, as the documents are: the client's serializer may write a number in a form the query does not take.
        using MemoryStream limitValue = JsonNumber(limit);
        using MemoryStream versionValue = JsonNumber(minScopeVersion);
        using MemoryStream nowValue = JsonNumber(now);
        using var embeddingValue = new MemoryStream(Json(json => WriteVector(json, embedding.Span)), writable: false);
        QueryDefinition query = new QueryDefinition(CosmosDbConstants.Queries.Search)
            .WithParameterStream(CosmosDbConstants.Queries.LimitParameter, limitValue)
            .WithParameterStream(CosmosDbConstants.Queries.MinScopeVersionParameter, versionValue)
            .WithParameterStream(CosmosDbConstants.Queries.NowParameter, nowValue)
            .WithParameterStream(CosmosDbConstants.Queries.EmbeddingParameter, embeddingValue);
        var found = new List<StoreRecord>();
        await foreach (JsonElement result in QueryAsync(query, scope, cancellationToken).ConfigureAwait(false))
        {
            found.Add(Record(result, withContent: true));
        }

        return found;
    }

    /// <inheritdoc/>
    protected override async ValueTask<long> CountRecordsAsync(CancellationToken cancellationToken)
    {
        long count = 0;
        await foreach (JsonElement result in QueryAsync(new QueryDefinition(CosmosDbConstants.Queries.Count), scope: null, cancellationToken).ConfigureAwait(false))
        {
            count += Number(result);
        }

        return count;
    }

    // A state read is linearizable only under strong consistency, or under bounded staleness while every read goes to the one region.
    // A client can only weaken the account's level, and a read strategy, when set, replaces the client's level for reads.
    private static void RequireConsistency(
        ConsistencyLevel accountLevel,
        ConsistencyLevel? clientLevel,
        ReadConsistencyStrategy? strategy,
        // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local (this method is the check)
        int writeRegions,
        int readRegions,
        bool allowWeakConsistency)
    {
        if (writeRegions > 1)
        {
            throw new InvalidOperationException(CosmosDbConstants.Messages.MultipleWriteRegions);
        }

        if (allowWeakConsistency)
        {
            return;
        }

        // LatestCommitted is a quorum read in the region that is read, which is what bounded staleness gives.
        ConsistencyLevel level = strategy switch
        {
            // The levels are declared from the strongest to the weakest.
            null => clientLevel > accountLevel ? clientLevel.Value : accountLevel,
            ReadConsistencyStrategy.GlobalStrong => accountLevel,
            ReadConsistencyStrategy.LatestCommitted => accountLevel > ConsistencyLevel.BoundedStaleness ? accountLevel : ConsistencyLevel.BoundedStaleness,
            _ => ConsistencyLevel.Eventual,
        };
        bool safe = level == ConsistencyLevel.Strong || (level == ConsistencyLevel.BoundedStaleness && readRegions <= 1);
        if (!safe)
        {
            throw new InvalidOperationException(string.Format(
                CultureInfo.InvariantCulture,
                CosmosDbConstants.Messages.WeakConsistency,
                accountLevel,
                clientLevel?.ToString() ?? CosmosDbConstants.Messages.NotSet,
                strategy?.ToString() ?? CosmosDbConstants.Messages.NotSet,
                readRegions));
        }
    }

    // The SDK does not escape '%', and it sends an unpaired surrogate as U+FFFD: either could give two names one container.
    private static string RequireName(string name, string paramName) =>
        !string.IsNullOrEmpty(name)
        && string.Equals(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(name)), name, StringComparison.Ordinal)
        && name.Length <= CosmosDbConstants.Limits.MaxNameLength
        && name[^1] != ' '
        && !name.Any(character => char.IsControl(character) || CosmosDbConstants.Messages.ForbiddenNameCharacters.Contains(character, StringComparison.Ordinal))
            ? name
            : throw new ArgumentException(
                string.Format(CultureInfo.InvariantCulture, CosmosDbConstants.Messages.InvalidName, name, CosmosDbConstants.Limits.MaxNameLength), paramName);

    // A 404 with a substatus is another failure, such as a replica that is behind: reading it as "no state" would show what was removed.
    private static bool IsAbsent(ResponseMessage response) =>
        response.StatusCode == HttpStatusCode.NotFound
        && (!response.Headers.TryGetValue(CosmosDbConstants.Documents.SubStatusHeader, out string subStatus)
            || string.Equals(subStatus, CosmosDbConstants.Documents.NoSubStatus, StringComparison.Ordinal));

    private static async ValueTask<JsonDocument> ReadJsonAsync(ResponseMessage response, CancellationToken cancellationToken)
    {
        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(response.Content, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static byte[] Json(Action<Utf8JsonWriter> value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer, s_json))
        {
            value(json);
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] Object(Action<Utf8JsonWriter> properties) => Json(json =>
    {
        json.WriteStartObject();
        properties(json);
        json.WriteEndObject();
    });

    private static MemoryStream JsonNumber(long value) => new(Json(json => json.WriteNumberValue(value)), writable: false);

    private static void WriteVector(Utf8JsonWriter json, ReadOnlySpan<float> vector)
    {
        json.WriteStartArray();
        foreach (float value in vector)
        {
            if (value == 0 && float.IsNegative(value))
            {
                json.WriteRawValue(CosmosDbConstants.Documents.NegativeZero);
            }
            else
            {
                json.WriteNumberValue(value);
            }
        }

        json.WriteEndArray();
    }

    private static void Write(Utf8JsonWriter json, StoreRecord record)
    {
        json.WriteString(CosmosDbConstants.Documents.Id, record.Key);
        json.WriteString(CosmosDbConstants.Documents.PartitionKey, record.Scope);
        json.WriteString(CosmosDbConstants.Documents.EntryId, record.EntryId);
        json.WriteNumber(CosmosDbConstants.Documents.ScopeVersion, record.ScopeVersion);
        json.WriteString(CosmosDbConstants.Documents.Question, record.Question);
        json.WriteString(CosmosDbConstants.Documents.Response, record.Response);
        if (record.Sources is not null)
        {
            json.WriteString(CosmosDbConstants.Documents.Sources, record.Sources);
        }

        if (record.Tenant is not null)
        {
            json.WriteString(CosmosDbConstants.Documents.Tenant, record.Tenant);
        }

        if (record.Details is not null)
        {
            json.WriteString(CosmosDbConstants.Documents.Details, record.Details);
        }

        json.WriteStartArray(CosmosDbConstants.Documents.Tags);
        foreach (string tag in record.Tags)
        {
            json.WriteStringValue(tag);
        }

        json.WriteEndArray();
        json.WritePropertyName(CosmosDbConstants.Documents.Embedding);
        WriteVector(json, record.Embedding.Span);
        json.WriteNumber(CosmosDbConstants.Documents.ExpiresAt, record.ExpiresAt);
    }

    private static StoreRecord Record(JsonElement document, bool withContent)
    {
        string[] tags = [.. document.GetProperty(CosmosDbConstants.Documents.Tags).EnumerateArray().Select(tag => tag.GetString()!)];
        float[] embedding = withContent
            ? [.. document.GetProperty(CosmosDbConstants.Documents.Embedding).EnumerateArray().Select(value => value.GetSingle())]
            : [];
        return new StoreRecord(
            document.GetProperty(CosmosDbConstants.Documents.PartitionKey).GetString()!,
            document.GetProperty(CosmosDbConstants.Documents.Id).GetString()!,
            document.GetProperty(CosmosDbConstants.Documents.EntryId).GetGuid(),
            Number(document.GetProperty(CosmosDbConstants.Documents.ScopeVersion)),
            withContent ? document.GetProperty(CosmosDbConstants.Documents.Question).GetString()! : string.Empty,
            withContent ? document.GetProperty(CosmosDbConstants.Documents.Response).GetString()! : string.Empty,
            tags,
            embedding,
            Number(document.GetProperty(CosmosDbConstants.Documents.ExpiresAt)))
        {
            Sources = withContent && document.TryGetProperty(CosmosDbConstants.Documents.Sources, out JsonElement sources) ? sources.GetString() : null,
            Tenant = document.TryGetProperty(CosmosDbConstants.Documents.Tenant, out JsonElement tenant) ? tenant.GetString() : null,
            Details = document.TryGetProperty(CosmosDbConstants.Documents.Details, out JsonElement details) ? details.GetString() : null,
        };
    }

    // Cosmos DB keeps numbers as doubles and can return a large whole number in exponent form.
    private static long Number(JsonElement element) => element.TryGetInt64(out long value) ? value : (long)element.GetDouble();

    private async ValueTask CreateContainerAsync(CancellationToken cancellationToken)
    {
        Database database = (await _client.CreateDatabaseIfNotExistsAsync(_databaseId, cancellationToken: cancellationToken).ConfigureAwait(false)).Database;

        // No vector index: a search compares every vector of its scope, so it is exact.
        var properties = new ContainerProperties(_container.Id, CosmosDbConstants.Documents.PartitionKeyPath)
        {
            VectorEmbeddingPolicy = new VectorEmbeddingPolicy(new Collection<Embedding>
            {
                new()
                {
                    Path = CosmosDbConstants.Documents.EmbeddingPath,
                    DataType = VectorDataType.Float32,
                    DistanceFunction = DistanceFunction.Cosine,
                    Dimensions = _dimensions,
                },
            }),
        };
        foreach (string path in CosmosDbConstants.Documents.UnindexedPaths)
        {
            properties.IndexingPolicy.ExcludedPaths.Add(new ExcludedPath { Path = path });
        }

        try
        {
            await database.CreateContainerIfNotExistsAsync(properties, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (CosmosException exception) when (exception.StatusCode == HttpStatusCode.BadRequest)
        {
            // The vNext emulator refuses excluded paths. Indexing them costs request units only, so create the container without.
            properties.IndexingPolicy.ExcludedPaths.Clear();
            await database.CreateContainerIfNotExistsAsync(properties, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    // A default time to live would expire scope states, which brings invalidated answers back; an index that is not consistent leaves
    // completed writes out of listings. The vNext emulator does not report the vector policy, so only a reported one is compared: without
    // a policy the search fails, which is loud.
    private static void RequireContainer(ContainerProperties properties, int dimensions)
    {
        bool usable = string.Equals(properties.PartitionKeyPath, CosmosDbConstants.Documents.PartitionKeyPath, StringComparison.Ordinal)
            && properties.DefaultTimeToLive is null or -1
            && properties.IndexingPolicy.IndexingMode == IndexingMode.Consistent
            && (properties.VectorEmbeddingPolicy?.Embeddings is not { Count: > 0 } embeddings
                || embeddings.Any(embedding =>
                    string.Equals(embedding.Path, CosmosDbConstants.Documents.EmbeddingPath, StringComparison.Ordinal)
                    && embedding.DataType == VectorDataType.Float32
                    && embedding.DistanceFunction == DistanceFunction.Cosine
                    && embedding.Dimensions == dimensions));
        if (!usable)
        {
            throw new InvalidOperationException(
                string.Format(CultureInfo.InvariantCulture, CosmosDbConstants.Messages.UnusableContainer, properties.Id, dimensions));
        }
    }

    private async ValueTask DeleteAsync(StoreRecord record, CancellationToken cancellationToken)
    {
        // Gone, or another entry's record by now: neither is this call's to delete.
        string condition = string.Format(CultureInfo.InvariantCulture, CosmosDbConstants.Queries.HasEntryId, record.EntryId);
        await ExecuteIfAsync(record.Scope, record.Key, condition, replacement: null, cancellationToken).ConfigureAwait(false);
    }

    // One batch: a patch the server applies only if the condition holds, then what depends on it, which replaces the item or, with no
    // replacement, deletes it. Returns success, NotFound or PreconditionFailed; nothing changed in the last two. Any other failure is thrown.
    private async ValueTask<HttpStatusCode> ExecuteIfAsync(string scope, string id, string condition, Stream? replacement, CancellationToken cancellationToken)
    {
        var options = new TransactionalBatchPatchItemRequestOptions { FilterPredicate = condition };
        TransactionalBatch batch = _container.CreateTransactionalBatch(new PartitionKey(scope))
            .PatchItem(id, [PatchOperation.Set(CosmosDbConstants.Documents.GuardPath, value: true)], options);
        batch = replacement is null ? batch.DeleteItem(id) : batch.ReplaceItemStream(id, replacement);
        using TransactionalBatchResponse response = await batch.ExecuteAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode && response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed))
        {
            throw new CosmosException(response.ErrorMessage, response.StatusCode, subStatusCode: 0, response.ActivityId, response.RequestCharge);
        }

        return response.StatusCode;
    }

    private async IAsyncEnumerable<JsonElement> QueryAsync(QueryDefinition query, string? scope, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var options = new QueryRequestOptions { PartitionKey = scope is null ? null : new PartitionKey(scope) };
        using FeedIterator iterator = _container.GetItemQueryStreamIterator(query, continuationToken: null, options);
        while (iterator.HasMoreResults)
        {
            using ResponseMessage response = await iterator.ReadNextAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument page = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
            foreach (JsonElement result in page.RootElement.GetProperty(CosmosDbConstants.Documents.QueryResults).EnumerateArray())
            {
                yield return result;
            }
        }
    }
}
