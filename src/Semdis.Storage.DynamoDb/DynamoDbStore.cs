using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Stores;
using Semdis.Storage.DynamoDb.Constants;

namespace Semdis.Storage.DynamoDb;

/// <summary>
/// A semantic cache store in one Amazon DynamoDB table, for one cache. Every cache of a table has partitions of its own: one for each
/// scope, with the scope state and one item for each entry. Every read is strongly consistent, and every write of a state or an entry is
/// conditional. The store never disposes the client.
/// </summary>
/// <remarks>
/// <para>
/// The store does not use a vector index of DynamoDB: a semantic lookup reads the whole scope and scores it in the application, so use it
/// for small scopes. With 1,000 entries of 1,536 dimensions and short answers, one lookup reads about 7 MB: about 1,700 read units, and
/// about 100 ms against DynamoDB local. That is longer than the default semantic lookup timeout of the chat middleware
/// (<c>SemdisChatTimeouts.SemanticLookup</c>, 50 ms), so raise it, or keep scopes to about a hundred entries. All entries of a scope
/// have one partition key, and one partition gives 3,000 read units a second: fewer than two such lookups a second for that scope,
/// unless DynamoDB splits the partition.
/// </para>
/// <para>
/// <c>RemoveAsync</c>, <c>RemoveByTagAsync</c> and <c>RemoveScopeAsync</c> read the whole scope too, at the same cost. Counting and
/// compaction scan the whole table. A write reads the record it replaces first. An entry must fit in one item of 400 KB.
/// </para>
/// <para>
/// Use one writing Region. A global table with multi-Region eventual consistency does not give the reads and conditional writes that
/// invalidation depends on, so the store refuses one unless <see cref="DynamoDbStoreOptions.AllowEventuallyConsistentReplicas"/> is set.
/// A client that answers from a cache of its own does not give them either.
/// </para>
/// </remarks>
[Experimental(DynamoDbConstants.ExperimentalId)]
public class DynamoDbStore : SemdisStoreBase
{
    private readonly IAmazonDynamoDB _client;
    private readonly string _table;
    private readonly bool _createTable;
    private readonly bool _allowEventuallyConsistentReplicas;

    // The start of every partition key of this cache.
    private readonly string _partitionPrefix;

    /// <summary>Initializes a new instance of the <see cref="DynamoDbStore"/> class.</summary>
    /// <param name="client">The client to call DynamoDB with.</param>
    /// <param name="context">The cache the store is built for.</param>
    /// <param name="options">The table options, or <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="client"/> or <paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The cache name or the table name is empty.</exception>
    public DynamoDbStore(IAmazonDynamoDB client, StoreCreationContext context, DynamoDbStoreOptions? options = null)
        : base(context)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (string.IsNullOrEmpty(context.CacheName))
        {
            throw new ArgumentException(DynamoDbConstants.Messages.NoCacheName, nameof(context));
        }

        options ??= new DynamoDbStoreOptions();
        if (string.IsNullOrEmpty(options.TableName))
        {
            throw new ArgumentException(DynamoDbConstants.Messages.NoTableName, nameof(options));
        }

        _client = client;
        _table = options.TableName;
        _createTable = options.CreateTable;
        _allowEventuallyConsistentReplicas = options.AllowEventuallyConsistentReplicas;

        // A hash of the UTF-16 code units, little-endian on every machine: any name of any length gives a short prefix, and two
        // different names never give one prefix.
        byte[] name = new byte[context.CacheName.Length * sizeof(char)];
        for (int i = 0; i < context.CacheName.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(name.AsSpan(i * sizeof(char)), context.CacheName[i]);
        }

        _partitionPrefix = Convert.ToHexStringLower(SHA256.HashData(name)) + DynamoDbConstants.Items.CacheSeparator;
    }

    /// <inheritdoc/>
    protected override bool KeepsTenants => true;

    /// <inheritdoc/>
    protected override async ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        for (int check = 0; check < DynamoDbConstants.Limits.TableChecks; check++)
        {
            try
            {
                TableDescription table = (await _client.DescribeTableAsync(new DescribeTableRequest { TableName = _table }, cancellationToken).ConfigureAwait(false)).Table;
                RequireKeys(table);
                RequireConsistentReplicas(table);
                if (table.TableStatus == TableStatus.ACTIVE || table.TableStatus == TableStatus.UPDATING)
                {
                    return;
                }
            }
            catch (ResourceNotFoundException exception)
            {
                if (!_createTable)
                {
                    throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, DynamoDbConstants.Messages.TableMissing, _table), exception);
                }

                await CreateTableAsync(cancellationToken).ConfigureAwait(false);
            }

            await Task.Delay(DynamoDbConstants.Limits.TableCheckDelayMilliseconds, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, DynamoDbConstants.Messages.TableNotReady, _table));
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreScopeState?> ReadStateAsync(string scope, CancellationToken cancellationToken)
    {
        Dictionary<string, AttributeValue>? item = await ReadItemAsync(scope, DynamoDbConstants.Items.StateSortKey, cancellationToken).ConfigureAwait(false);
        return item is null ? null : new StoreScopeState(Number(item, DynamoDbConstants.Attributes.Version), item[DynamoDbConstants.Attributes.Data].S);
    }

    /// <inheritdoc/>
    protected override async ValueTask<bool> TryWriteStateAsync(string scope, StoreScopeState state, CancellationToken cancellationToken)
    {
        Dictionary<string, AttributeValue> item = KeyOf(scope, DynamoDbConstants.Items.StateSortKey);
        item.Add(DynamoDbConstants.Attributes.Version, NumberValue(state.Version));
        item.Add(DynamoDbConstants.Attributes.Data, new AttributeValue { S = state.Data });
        var request = new PutItemRequest { TableName = _table, Item = item };

        // No state counts as version 0, so only version 1 may be written where there is none.
        if (state.Version == 1)
        {
            request.ConditionExpression = DynamoDbConstants.Expressions.NoItem;
            request.ExpressionAttributeNames = new(StringComparer.Ordinal) { [DynamoDbConstants.Expressions.PartitionKeyName] = DynamoDbConstants.Attributes.PartitionKey };
        }
        else
        {
            request.ConditionExpression = DynamoDbConstants.Expressions.SameVersion;
            request.ExpressionAttributeNames = new(StringComparer.Ordinal) { [DynamoDbConstants.Expressions.VersionName] = DynamoDbConstants.Attributes.Version };
            request.ExpressionAttributeValues = new(StringComparer.Ordinal) { [DynamoDbConstants.Expressions.VersionValue] = NumberValue(state.Version - 1) };
        }

        try
        {
            await _client.PutItemAsync(request, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            // Also the answer when the client retried a write that was applied: the base reads the state to find out.
            return false;
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreRecord?> ReadRecordAsync(string scope, string key, CancellationToken cancellationToken)
    {
        Dictionary<string, AttributeValue>? item = await ReadItemAsync(scope, DynamoDbConstants.Items.RecordPrefix + key, cancellationToken).ConfigureAwait(false);
        return item is null ? null : RecordOf(item, withContent: true);
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreWriteOutcome> WriteRecordAsync(StoreRecord record, CancellationToken cancellationToken)
    {
        Dictionary<string, AttributeValue> item = ItemOf(record);
        long size = SizeOf(item);
        if (size > DynamoDbConstants.Limits.MaxItemBytes)
        {
            throw new CacheEntryTooLargeException(size, DynamoDbConstants.Limits.MaxItemBytes);
        }

        // The SDK sends a write again when its reply is lost, also one that was applied. So a write is conditional on the record that was
        // there before it: once applied, the condition no longer holds, and a record written since is never replaced by the second send.
        // One case is left: if a newer record was written and deleted in between, the key is empty again and the old record is written
        // back. An invalidation that targeted the old record still hides it.
        string sortKey = DynamoDbConstants.Items.RecordPrefix + record.Key;
        Dictionary<string, AttributeValue>? stored = await ReadItemAsync(record.Scope, sortKey, cancellationToken).ConfigureAwait(false);
        while (true)
        {
            if (stored is not null && Number(stored, DynamoDbConstants.Attributes.Version) > record.ScopeVersion)
            {
                return StoreWriteOutcome.Superseded;
            }

            StoreWriteOutcome outcome = stored is null ? StoreWriteOutcome.Inserted : StoreWriteOutcome.Replaced;
            try
            {
                await _client.PutItemAsync(PutOver(item, stored), cancellationToken).ConfigureAwait(false);
                return outcome;
            }
            catch (ConditionalCheckFailedException exception)
            {
                stored = exception.Item is { Count: > 0 } found ? found : null;

                // A record of the same version is this write, sent twice, or one written while this call ran. The latter may have
                // replaced this one already, so this one counts as written just before it and is not written again.
                if (stored is not null && Number(stored, DynamoDbConstants.Attributes.Version) == record.ScopeVersion)
                {
                    return outcome;
                }
            }
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask DeleteRecordsAsync(IReadOnlyList<StoreRecord> records, CancellationToken cancellationToken)
    {
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = DynamoDbConstants.Limits.DeleteParallelism, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(records, parallel, async (record, token) =>
        {
            var request = new DeleteItemRequest
            {
                TableName = _table,
                Key = KeyOf(record.Scope, DynamoDbConstants.Items.RecordPrefix + record.Key),
                ConditionExpression = DynamoDbConstants.Expressions.SameEntryId,
                ExpressionAttributeNames = new(StringComparer.Ordinal) { [DynamoDbConstants.Expressions.EntryIdName] = DynamoDbConstants.Attributes.EntryId },
                ExpressionAttributeValues = new(StringComparer.Ordinal) { [DynamoDbConstants.Expressions.EntryIdValue] = EntryIdValue(record.EntryId) },
            };
            try
            {
                await _client.DeleteItemAsync(request, token).ConfigureAwait(false);
            }
            catch (ConditionalCheckFailedException)
            {
                // Gone, or written again since: left alone.
            }
        }).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    protected override IAsyncEnumerable<StoreRecord> ListRecordsAsync(string? scope, bool withContent, CancellationToken cancellationToken)
        => scope is null ? ScanRecordsAsync(withContent, cancellationToken) : QueryRecordsAsync(scope, withContent, cancellationToken);

    /// <inheritdoc/>
    protected override async ValueTask<long> CountRecordsAsync(CancellationToken cancellationToken)
    {
        ScanRequest request = ScanOfCache();
        request.Select = Select.COUNT;
        long count = 0;
        do
        {
            ScanResponse response = await _client.ScanAsync(request, cancellationToken).ConfigureAwait(false);
            count += response.Count.GetValueOrDefault();
            request.ExclusiveStartKey = response.LastEvaluatedKey;
        }
        while (request.ExclusiveStartKey is { Count: > 0 });

        return count;
    }

    private static AttributeValue NumberValue(long number) => new() { N = number.ToString(CultureInfo.InvariantCulture) };

    private static AttributeValue EntryIdValue(Guid entryId) => new() { S = entryId.ToString(DynamoDbConstants.Items.EntryIdFormat) };

    private static long Number(Dictionary<string, AttributeValue> item, string name) => long.Parse(item[name].N, CultureInfo.InvariantCulture);

    // The size DynamoDB counts against its item limit: attribute names and values. Numbers are counted at their largest.
    private static long SizeOf(Dictionary<string, AttributeValue> item)
    {
        long size = 0;
        foreach ((string name, AttributeValue value) in item)
        {
            size += Encoding.UTF8.GetByteCount(name);
            if (value.S is { } text)
            {
                size += Encoding.UTF8.GetByteCount(text);
            }
            else if (value.N is not null)
            {
                size += DynamoDbConstants.Limits.MaxNumberBytes;
            }
            else if (value.B is { } bytes)
            {
                size += bytes.Length;
            }
            else
            {
                size += DynamoDbConstants.Limits.ListBytes
                    + value.L.Sum(element => (long)DynamoDbConstants.Limits.ListElementBytes + Encoding.UTF8.GetByteCount(element.S));
            }
        }

        return size;
    }

    private static void RequireKeys(TableDescription table)
    {
        bool usable = table.KeySchema is { Count: 2 } keys
            && keys.Exists(key => key.KeyType == KeyType.HASH && string.Equals(key.AttributeName, DynamoDbConstants.Attributes.PartitionKey, StringComparison.Ordinal))
            && keys.Exists(key => key.KeyType == KeyType.RANGE && string.Equals(key.AttributeName, DynamoDbConstants.Attributes.SortKey, StringComparison.Ordinal))
            && table.AttributeDefinitions is { } attributes
            && keys.TrueForAll(key => attributes.Exists(attribute =>
                attribute.AttributeType == ScalarAttributeType.S && string.Equals(attribute.AttributeName, key.AttributeName, StringComparison.Ordinal)));

        // With other keys two items could be one, a record could even replace a scope state.
        if (!usable)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, DynamoDbConstants.Messages.WrongKeys, table.TableName));
        }
    }

    // Replicas that are only eventually consistent keep a scope state each: an invalidation made in one Region can be unseen in another,
    // or be lost to a state written there at the same time, and a removed answer is read again.
    private void RequireConsistentReplicas(TableDescription table)
    {
        if (!_allowEventuallyConsistentReplicas && table.Replicas is { Count: > 0 } && table.MultiRegionConsistency != MultiRegionConsistency.STRONG)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, DynamoDbConstants.Messages.EventuallyConsistentReplicas, table.TableName));
        }
    }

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

    private async Task CreateTableAsync(CancellationToken cancellationToken)
    {
        var request = new CreateTableRequest
        {
            TableName = _table,
            AttributeDefinitions =
            [
                new AttributeDefinition(DynamoDbConstants.Attributes.PartitionKey, ScalarAttributeType.S),
                new AttributeDefinition(DynamoDbConstants.Attributes.SortKey, ScalarAttributeType.S),
            ],
            KeySchema =
            [
                new KeySchemaElement(DynamoDbConstants.Attributes.PartitionKey, KeyType.HASH),
                new KeySchemaElement(DynamoDbConstants.Attributes.SortKey, KeyType.RANGE),
            ],
            BillingMode = BillingMode.PAY_PER_REQUEST,
        };
        try
        {
            await _client.CreateTableAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (ResourceInUseException)
        {
            // Another store or process is creating it.
        }
    }

    // A write of the item that applies only while the stored record is the given one, or while there is none.
    private PutItemRequest PutOver(Dictionary<string, AttributeValue> item, Dictionary<string, AttributeValue>? stored)
    {
        var request = new PutItemRequest
        {
            TableName = _table,
            Item = item,
            ReturnValuesOnConditionCheckFailure = ReturnValuesOnConditionCheckFailure.ALL_OLD,
        };
        if (stored is null)
        {
            request.ConditionExpression = DynamoDbConstants.Expressions.NoItem;
            request.ExpressionAttributeNames = new(StringComparer.Ordinal) { [DynamoDbConstants.Expressions.PartitionKeyName] = DynamoDbConstants.Attributes.PartitionKey };
        }
        else
        {
            request.ConditionExpression = DynamoDbConstants.Expressions.SameEntryId;
            request.ExpressionAttributeNames = new(StringComparer.Ordinal) { [DynamoDbConstants.Expressions.EntryIdName] = DynamoDbConstants.Attributes.EntryId };
            request.ExpressionAttributeValues = new(StringComparer.Ordinal) { [DynamoDbConstants.Expressions.EntryIdValue] = stored[DynamoDbConstants.Attributes.EntryId] };
        }

        return request;
    }

    private Dictionary<string, AttributeValue> KeyOf(string scope, string sortKey) => new(StringComparer.Ordinal)
    {
        [DynamoDbConstants.Attributes.PartitionKey] = new AttributeValue { S = _partitionPrefix + scope },
        [DynamoDbConstants.Attributes.SortKey] = new AttributeValue { S = sortKey },
    };

    private async ValueTask<Dictionary<string, AttributeValue>?> ReadItemAsync(string scope, string sortKey, CancellationToken cancellationToken)
    {
        var request = new GetItemRequest { TableName = _table, Key = KeyOf(scope, sortKey), ConsistentRead = true };
        GetItemResponse response = await _client.GetItemAsync(request, cancellationToken).ConfigureAwait(false);
        return response.Item is { Count: > 0 } item ? item : null;
    }

    private Dictionary<string, AttributeValue> ItemOf(StoreRecord record)
    {
        Dictionary<string, AttributeValue> item = KeyOf(record.Scope, DynamoDbConstants.Items.RecordPrefix + record.Key);
        item.Add(DynamoDbConstants.Attributes.EntryId, EntryIdValue(record.EntryId));
        item.Add(DynamoDbConstants.Attributes.Version, NumberValue(record.ScopeVersion));
        item.Add(DynamoDbConstants.Attributes.Question, new AttributeValue { S = record.Question });
        item.Add(DynamoDbConstants.Attributes.Response, new AttributeValue { S = record.Response });
        item.Add(DynamoDbConstants.Attributes.Embedding, new AttributeValue { B = new MemoryStream(BytesOf(record.Embedding.Span)) });
        item.Add(DynamoDbConstants.Attributes.ExpiresAt, NumberValue(record.ExpiresAt));
        if (record.Tags.Count > 0)
        {
            item.Add(DynamoDbConstants.Attributes.Tags, new AttributeValue { L = [.. record.Tags.Select(tag => new AttributeValue { S = tag })] });
        }

        if (record.Sources is not null)
        {
            item.Add(DynamoDbConstants.Attributes.Sources, new AttributeValue { S = record.Sources });
        }

        if (record.Tenant is not null)
        {
            item.Add(DynamoDbConstants.Attributes.Tenant, new AttributeValue { S = record.Tenant });
        }

        if (record.Details is not null)
        {
            item.Add(DynamoDbConstants.Attributes.Details, new AttributeValue { S = record.Details });
        }

        return item;
    }

    private StoreRecord RecordOf(Dictionary<string, AttributeValue> item, bool withContent) => new(
        item[DynamoDbConstants.Attributes.PartitionKey].S[_partitionPrefix.Length..],
        item[DynamoDbConstants.Attributes.SortKey].S[DynamoDbConstants.Items.RecordPrefix.Length..],
        Guid.ParseExact(item[DynamoDbConstants.Attributes.EntryId].S, DynamoDbConstants.Items.EntryIdFormat),
        Number(item, DynamoDbConstants.Attributes.Version),
        withContent ? item[DynamoDbConstants.Attributes.Question].S : string.Empty,
        withContent ? item[DynamoDbConstants.Attributes.Response].S : string.Empty,
        item.TryGetValue(DynamoDbConstants.Attributes.Tags, out AttributeValue? tags) ? [.. tags.L.Select(tag => tag.S)] : [],
        withContent ? VectorOf(item[DynamoDbConstants.Attributes.Embedding].B.ToArray()) : default(ReadOnlyMemory<float>),
        Number(item, DynamoDbConstants.Attributes.ExpiresAt))
    {
        Sources = item.TryGetValue(DynamoDbConstants.Attributes.Sources, out AttributeValue? sources) ? sources.S : null,
        Tenant = item.TryGetValue(DynamoDbConstants.Attributes.Tenant, out AttributeValue? tenant) ? tenant.S : null,
        Details = item.TryGetValue(DynamoDbConstants.Attributes.Details, out AttributeValue? details) ? details.S : null,
    };

    private async IAsyncEnumerable<StoreRecord> QueryRecordsAsync(string scope, bool withContent, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var request = new QueryRequest
        {
            TableName = _table,
            ConsistentRead = true,
            KeyConditionExpression = DynamoDbConstants.Expressions.RecordsOfPartition,
            ExpressionAttributeNames = KeyNames(withContent),
            ExpressionAttributeValues = new(StringComparer.Ordinal)
            {
                [DynamoDbConstants.Expressions.PartitionKeyValue] = new AttributeValue { S = _partitionPrefix + scope },
                [DynamoDbConstants.Expressions.SortKeyValue] = new AttributeValue { S = DynamoDbConstants.Items.RecordPrefix },
            },
            ProjectionExpression = withContent ? null : DynamoDbConstants.Expressions.WithoutContent,
        };
        do
        {
            QueryResponse response = await _client.QueryAsync(request, cancellationToken).ConfigureAwait(false);
            foreach (Dictionary<string, AttributeValue> item in response.Items ?? [])
            {
                yield return RecordOf(item, withContent);
            }

            request.ExclusiveStartKey = response.LastEvaluatedKey;
        }
        while (request.ExclusiveStartKey is { Count: > 0 });
    }

    private async IAsyncEnumerable<StoreRecord> ScanRecordsAsync(bool withContent, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ScanRequest request = ScanOfCache();
        if (!withContent)
        {
            request.ExpressionAttributeNames = KeyNames(withContent);
            request.ProjectionExpression = DynamoDbConstants.Expressions.WithoutContent;
        }

        do
        {
            ScanResponse response = await _client.ScanAsync(request, cancellationToken).ConfigureAwait(false);
            foreach (Dictionary<string, AttributeValue> item in response.Items ?? [])
            {
                yield return RecordOf(item, withContent);
            }

            request.ExclusiveStartKey = response.LastEvaluatedKey;
        }
        while (request.ExclusiveStartKey is { Count: > 0 });
    }

    // Every record of this cache. The scope states are left out by their sort key.
    private ScanRequest ScanOfCache() => new()
    {
        TableName = _table,
        ConsistentRead = true,
        FilterExpression = DynamoDbConstants.Expressions.RecordsOfCache,
        ExpressionAttributeNames = KeyNames(withContent: true),
        ExpressionAttributeValues = new(StringComparer.Ordinal)
        {
            [DynamoDbConstants.Expressions.PartitionKeyValue] = new AttributeValue { S = _partitionPrefix },
            [DynamoDbConstants.Expressions.SortKeyValue] = new AttributeValue { S = DynamoDbConstants.Items.RecordPrefix },
        },
    };

    // DynamoDB refuses a name that no expression uses, so the names of the projection are given only with it.
    private static Dictionary<string, string> KeyNames(bool withContent)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [DynamoDbConstants.Expressions.PartitionKeyName] = DynamoDbConstants.Attributes.PartitionKey,
            [DynamoDbConstants.Expressions.SortKeyName] = DynamoDbConstants.Attributes.SortKey,
        };
        if (!withContent)
        {
            names.Add(DynamoDbConstants.Expressions.EntryIdName, DynamoDbConstants.Attributes.EntryId);
            names.Add(DynamoDbConstants.Expressions.VersionName, DynamoDbConstants.Attributes.Version);
            names.Add(DynamoDbConstants.Expressions.TagsName, DynamoDbConstants.Attributes.Tags);
            names.Add(DynamoDbConstants.Expressions.ExpiresAtName, DynamoDbConstants.Attributes.ExpiresAt);
            names.Add(DynamoDbConstants.Expressions.TenantName, DynamoDbConstants.Attributes.Tenant);
            names.Add(DynamoDbConstants.Expressions.DetailsName, DynamoDbConstants.Attributes.Details);
        }

        return names;
    }
}
