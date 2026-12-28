using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using MongoDB.Bson;
using MongoDB.Driver;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Stores;
using Semdis.Storage.MongoDb.Constants;
using Fields = Semdis.Storage.MongoDb.Constants.MongoDbConstants.Fields;
using Server = Semdis.Storage.MongoDb.Constants.MongoDbConstants.Server;

namespace Semdis.Storage.MongoDb;

/// <summary>
/// A <see cref="SemdisStoreBase"/> on MongoDB. Each named cache has two collections: <c>semdis_records_&lt;cache&gt;</c> holds one
/// document per scope and exact-match key, and <c>semdis_state_&lt;cache&gt;</c> holds one never-deleted state per scope. It needs no
/// replica set, no transactions and no vector search index.
/// </summary>
/// <remarks>
/// <para>
/// Whatever the database or client is set to, the store reads from the primary with at least majority read concern and writes with
/// majority, journaled write concern. The write concern replaces the client's whole setting, its <c>wTimeout</c> included: while
/// no majority can acknowledge, a write waits until the cancellation token or a client timeout ends it.
/// </para>
/// <para>
/// On a replica set or a sharded cluster, a primary that was just replaced can still answer with old data. So the store reads scope
/// states, and lists records for removals and compaction, with linearizable read concern: each such read costs a round trip to a
/// majority, and fails when no majority answers in time, rather than answer from old data. MongoDB promises linearizability for
/// reads of one document, which a state read is; for a listing the store relies on the same check that the server is still the
/// primary. Lookups read the records themselves with majority read concern, so while a primary is being replaced a lookup can return an
/// answer that was just replaced, but never one that was removed. A standalone server has no second primary and refuses such reads. The store asks once what the server is, so restart
/// the application after turning a standalone into a replica set.
/// </para>
/// <para>
/// Before its first operation the store refuses the <c>local</c> database, and records or state collections that are capped, sharded or
/// have a time-to-live or another unique index. Do not add one later: it is not checked again.
/// </para>
/// <para>
/// A semantic lookup reads every record of the scope and scores it in .NET, so it is exact and suits small scopes. Removal by id,
/// scope or tag also lists the whole scope, and compaction lists the whole cache. An entry over MongoDB's 16 MB document limit is
/// rejected as too large. Errors from the database surface as the exceptions the driver throws.
/// </para>
/// </remarks>
[Experimental(MongoDbConstants.Diagnostics.ExperimentalId)]
public class MongoDbStore : SemdisStoreBase
{
    private readonly IMongoDatabase _database;
    private readonly IMongoCollection<BsonDocument> _records;
    private readonly IMongoCollection<BsonDocument> _states;
    private readonly IMongoCollection<BsonDocument> _linearizableRecords;
    private readonly IMongoCollection<BsonDocument> _linearizableStates;

    // Stays true until the server is known to be a standalone, so an unproven server fails a read rather than answer it weakly.
    private bool _linearizable = true;

    /// <summary>Initializes a new instance of the <see cref="MongoDbStore"/> class for one named cache.</summary>
    /// <param name="database">The database that holds the collections. The store does not dispose its client.</param>
    /// <param name="context">The cache name, settings and clock.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The cache name cannot name a MongoDB collection.</exception>
    public MongoDbStore(IMongoDatabase database, StoreCreationContext context)
        : base(context)
    {
        ArgumentNullException.ThrowIfNull(database);
        string cache = context.CacheName;

        // The records prefix is the longer one, so a name that fits it fits both collections.
        int most = MongoDbConstants.Limits.MaxNamespaceBytes
            - Encoding.UTF8.GetByteCount(database.DatabaseNamespace.DatabaseName)
            - 1
            - MongoDbConstants.Names.RecordsPrefix.Length;

        // Two names with different unpaired surrogates would be sent as the same bytes, and share their data.
        if (cache.AsSpan().ContainsAny(MongoDbConstants.Names.Forbidden) || cache.Contains(MongoDbConstants.Names.SystemMarker, StringComparison.Ordinal) || !string.Equals(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(cache)), cache, StringComparison.Ordinal) || Encoding.UTF8.GetByteCount(cache) > most)
        {
            throw new ArgumentException(string.Format(CultureInfo.InvariantCulture, MongoDbConstants.Messages.InvalidCacheName, cache, most), nameof(context));
        }

        _database = database;
        _records = Open(database, MongoDbConstants.Names.RecordsPrefix + cache);
        _states = Open(database, MongoDbConstants.Names.StatesPrefix + cache);
        _linearizableRecords = _records.WithReadConcern(ReadConcern.Linearizable);
        _linearizableStates = _states.WithReadConcern(ReadConcern.Linearizable);
    }

    /// <inheritdoc/>
    protected override bool KeepsTenants => true;

    /// <inheritdoc/>
    protected override async ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        if (string.Equals(_database.DatabaseNamespace.DatabaseName, MongoDbConstants.Names.LocalDatabase, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(MongoDbConstants.Messages.LocalDatabase);
        }

        _linearizable = await HasOtherNodesAsync(cancellationToken).ConfigureAwait(false);
        await RefuseUnsafeCollectionsAsync(cancellationToken).ConfigureAwait(false);
        var index = new CreateIndexModel<BsonDocument>(Builders<BsonDocument>.IndexKeys.Ascending(Fields.Scope));
        await _records.Indexes.CreateOneAsync(index, options: null, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreScopeState?> ReadStateAsync(string scope, CancellationToken cancellationToken)
    {
        BsonDocument? document = _linearizable
            ? await FirstAsync(_linearizableStates, scope, projection: null, cancellationToken, MongoDbConstants.Limits.StateReadMaxTime).ConfigureAwait(false)
            : await FirstAsync(_states, scope, projection: null, cancellationToken).ConfigureAwait(false);
        return document is null ? null : new StoreScopeState(document[Fields.Version].AsInt64, document[Fields.Data].AsString);
    }

    /// <inheritdoc/>
    protected override async ValueTask<bool> TryWriteStateAsync(string scope, StoreScopeState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        var document = new BsonDocument
        {
            { Fields.Id, scope },
            { Fields.Version, state.Version },
            { Fields.Data, state.Data },
        };

        // The first state is an insert, which fails when the scope has one already.
        if (state.Version == 1)
        {
            try
            {
                await _states.InsertOneAsync(document, options: null, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (MongoWriteException exception) when (IsDuplicateKey(exception))
            {
                return false;
            }
        }

        FilterDefinition<BsonDocument> previous = ById(scope) & Builders<BsonDocument>.Filter.Eq(Fields.Version, state.Version - 1);
        ReplaceOneResult result = await _states.ReplaceOneAsync(previous, document, options: default(ReplaceOptions), cancellationToken).ConfigureAwait(false);
        return result.ModifiedCount == 1;
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreRecord?> ReadRecordAsync(string scope, string key, CancellationToken cancellationToken)
    {
        BsonDocument? document = await FirstAsync(_records, IdOf(scope, key), projection: null, cancellationToken).ConfigureAwait(false);
        return document is null ? null : RecordOf(document, withContent: true);
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreWriteOutcome> WriteRecordAsync(StoreRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        BsonDocument document = DocumentOf(record);
        string id = document[Fields.Id].AsString;
        FilterDefinition<BsonDocument> notNewer = ById(id) & Builders<BsonDocument>.Filter.Lte(Fields.Version, record.ScopeVersion);
        var upsert = new ReplaceOptions { IsUpsert = true };

        for (int attempt = 0; attempt < MongoDbConstants.Limits.MaxWriteAttempts; attempt++)
        {
            try
            {
                ReplaceOneResult result = await _records.ReplaceOneAsync(notNewer, document, upsert, cancellationToken).ConfigureAwait(false);
                return result.MatchedCount == 0 ? StoreWriteOutcome.Inserted : StoreWriteOutcome.Replaced;
            }
            catch (MongoWriteException exception) when (IsDuplicateKey(exception))
            {
                // The filter matched nothing and the insert found the id taken: by a newer record, or by one that was inserted
                // just now and may be older. Only the stored version tells them apart.
                BsonDocument? stored = await FirstAsync(_records, id, Builders<BsonDocument>.Projection.Include(Fields.Version), cancellationToken).ConfigureAwait(false);
                if (stored is not null && stored[Fields.Version].AsInt64 > record.ScopeVersion)
                {
                    return StoreWriteOutcome.Superseded;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException && document.ToBson() is { Length: > MongoDbConstants.Limits.MaxDocumentBytes } bytes)
            {
                // Neither the driver nor the server has one error for this, so the size is measured once a write has failed.
                throw new CacheEntryTooLargeException(bytes.Length, MongoDbConstants.Limits.MaxDocumentBytes);
            }
        }

        throw new InvalidOperationException(MongoDbConstants.Messages.WriteNotCompleted);
    }

    /// <inheritdoc/>
    protected override async ValueTask DeleteRecordsAsync(IReadOnlyList<StoreRecord> records, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
        {
            return;
        }

        // Each delete matches the id and the entry id together, so a record written since stays.
        FilterDefinitionBuilder<BsonDocument> filter = Builders<BsonDocument>.Filter;
        FilterDefinition<BsonDocument> any = filter.Or(records.Select(record =>
            ById(IdOf(record.Scope, record.Key)) & filter.Eq(Fields.EntryId, BinaryOf(record.EntryId))));
        await _records.DeleteManyAsync(any, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    protected override async IAsyncEnumerable<StoreRecord> ListRecordsAsync(string? scope, bool withContent, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        FilterDefinition<BsonDocument> filter = scope is null
            ? Builders<BsonDocument>.Filter.Empty
            : Builders<BsonDocument>.Filter.Eq(Fields.Scope, scope);
        var options = new FindOptions<BsonDocument>();
        if (!withContent)
        {
            options.Projection = Builders<BsonDocument>.Projection.Exclude(Fields.Question).Exclude(Fields.Response).Exclude(Fields.Sources).Exclude(Fields.Embedding);
        }

        // Removals and compaction list without content, and must not miss a record. A lookup that reads old data loses a hit or
        // finds an answer that was just replaced; a removed one is hidden by the state.
        IMongoCollection<BsonDocument> records = _records;
        if (!withContent && _linearizable)
        {
            records = _linearizableRecords;
            options.MaxTime = MongoDbConstants.Limits.ListingMaxTime;
        }

        using IAsyncCursor<BsonDocument> cursor = await records.FindAsync(filter, options, cancellationToken).ConfigureAwait(false);
        while (await cursor.MoveNextAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (BsonDocument document in cursor.Current)
            {
                yield return RecordOf(document, withContent);
            }
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<long> CountRecordsAsync(CancellationToken cancellationToken)
        => await _records.CountDocumentsAsync(Builders<BsonDocument>.Filter.Empty, options: null, cancellationToken).ConfigureAwait(false);

    private static async Task<BsonDocument?> FirstAsync(IMongoCollection<BsonDocument> collection, string id, ProjectionDefinition<BsonDocument>? projection, CancellationToken cancellationToken, TimeSpan? maxTime = null)
    {
        var options = new FindOptions<BsonDocument> { Limit = 1, MaxTime = maxTime };
        if (projection is not null)
        {
            options.Projection = projection;
        }

        using IAsyncCursor<BsonDocument> cursor = await collection.FindAsync(ById(id), options, cancellationToken).ConfigureAwait(false);
        return await cursor.FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    // Whether another node can take over as primary. Only a server that is clearly a standalone has none.
    private async Task<bool> HasOtherNodesAsync(CancellationToken cancellationToken)
    {
        BsonDocument reply = await _database
            .RunCommandAsync<BsonDocument>(new BsonDocument(Server.Hello, 1), ReadPreference.Primary, cancellationToken)
            .ConfigureAwait(false);
        if (reply.Contains(Server.SetName) || (reply.TryGetValue(Server.Message, out BsonValue message) && message == Server.RouterMessage))
        {
            return true;
        }

        return !reply.Contains(Server.Message) && !reply.GetValue(Server.UninitiatedMember, false).ToBoolean() && reply.GetValue(Server.WritablePrimary, false).ToBoolean()
            ? false
            : throw new InvalidOperationException(MongoDbConstants.Messages.UnknownTopology);
    }

    // A collection that drops documents on its own, or refuses some, breaks the guarantees of the base.
    private async Task RefuseUnsafeCollectionsAsync(CancellationToken cancellationToken)
    {
        string[] names = [_records.CollectionNamespace.CollectionName, _states.CollectionNamespace.CollectionName];
        var filter = new ListCollectionsOptions { Filter = Builders<BsonDocument>.Filter.In(Server.Name, names) };
        using (IAsyncCursor<BsonDocument> collections = await _database.ListCollectionsAsync(filter, cancellationToken).ConfigureAwait(false))
        {
            foreach (BsonDocument collection in await collections.ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                BsonDocument options = collection.GetValue(Server.Options, new BsonDocument()).AsBsonDocument;
                if (options.GetValue(Server.Capped, false).ToBoolean() || options.Contains(Server.ExpireAfterSeconds))
                {
                    throw Unsafe(collection[Server.Name].AsString);
                }
            }
        }

        foreach (IMongoCollection<BsonDocument> collection in new[] { _records, _states })
        {
            // Each shard has an _id index of its own, so with another shard key one record could be stored twice.
            BsonDocument stats = await _database
                .RunCommandAsync<BsonDocument>(new BsonDocument(Server.CollectionStats, collection.CollectionNamespace.CollectionName), ReadPreference.Primary, cancellationToken)
                .ConfigureAwait(false);
            if (stats.GetValue(Server.Sharded, false).ToBoolean())
            {
                throw Unsafe(collection.CollectionNamespace.CollectionName);
            }

            using IAsyncCursor<BsonDocument> indexes = await collection.Indexes.ListAsync(cancellationToken).ConfigureAwait(false);
            foreach (BsonDocument index in await indexes.ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                if (index.Contains(Server.ExpireAfterSeconds)
                    || (!string.Equals(index[Server.Name].AsString, MongoDbConstants.Names.IdIndex, StringComparison.Ordinal) && index.GetValue(Server.Unique, false).ToBoolean()))
                {
                    throw Unsafe(collection.CollectionNamespace.CollectionName);
                }
            }
        }

        static InvalidOperationException Unsafe(string collection)
            => new(string.Format(CultureInfo.InvariantCulture, MongoDbConstants.Messages.UnsafeCollection, collection));
    }

    // The safety of the store depends on these, so they are set here and not left to the client's settings.
    private static IMongoCollection<BsonDocument> Open(IMongoDatabase database, string name) => database
        .GetCollection<BsonDocument>(name)
        .WithReadPreference(ReadPreference.Primary)
        .WithReadConcern(ReadConcern.Majority)
        .WithWriteConcern(WriteConcern.WMajority.With(journal: true));

    private static bool IsDuplicateKey(MongoWriteException exception) => exception.WriteError?.Category == ServerErrorCategory.DuplicateKey;

    private static FilterDefinition<BsonDocument> ById(string id) => Builders<BsonDocument>.Filter.Eq(Fields.Id, id);

    private static string IdOf(string scope, string key) => scope + MongoDbConstants.Names.IdSeparator + key;

    private static BsonBinaryData BinaryOf(Guid id) => new(id, GuidRepresentation.Standard);

    private static BsonDocument DocumentOf(StoreRecord record) => new()
    {
        { Fields.Id, IdOf(record.Scope, record.Key) },
        { Fields.Scope, record.Scope },
        { Fields.Key, record.Key },
        { Fields.EntryId, BinaryOf(record.EntryId) },
        { Fields.Version, record.ScopeVersion },
        { Fields.Question, record.Question },
        { Fields.Response, record.Response },
        { Fields.Tags, new BsonArray(record.Tags) },
        { Fields.Embedding, new BsonBinaryData(BytesOf(record.Embedding.Span)) },
        { Fields.ExpiresAt, record.ExpiresAt },
        { Fields.Sources, record.Sources, record.Sources is not null },
        { Fields.Tenant, record.Tenant, record.Tenant is not null },
        { Fields.Details, record.Details, record.Details is not null },
    };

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

    private static StoreRecord RecordOf(BsonDocument document, bool withContent) => new(
        document[Fields.Scope].AsString,
        document[Fields.Key].AsString,
        document[Fields.EntryId].AsBsonBinaryData.ToGuid(GuidRepresentation.Standard),
        document[Fields.Version].AsInt64,
        withContent ? document[Fields.Question].AsString : string.Empty,
        withContent ? document[Fields.Response].AsString : string.Empty,
        [.. document[Fields.Tags].AsBsonArray.Select(tag => tag.AsString)],
        withContent ? VectorOf(document[Fields.Embedding].AsByteArray) : default(ReadOnlyMemory<float>),
        document[Fields.ExpiresAt].AsInt64)
    {
        Sources = document.TryGetValue(Fields.Sources, out BsonValue sources) ? sources.AsString : null,
        Tenant = document.TryGetValue(Fields.Tenant, out BsonValue tenant) ? tenant.AsString : null,
        Details = document.TryGetValue(Fields.Details, out BsonValue details) ? details.AsString : null,
    };
}
