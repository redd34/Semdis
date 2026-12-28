using System.Diagnostics.CodeAnalysis;
using MongoDB.Driver;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Storage.MongoDb.Constants;

namespace Semdis.Storage.MongoDb;

/// <summary>
/// Creates a <see cref="MongoDbStore"/> for each named cache, all in one MongoDB database. The factory never disposes the client.
/// With dependency injection, register an <see cref="IMongoDatabase"/> and select the store with
/// <c>UseStore&lt;MongoDbStoreFactory&gt;()</c>.
/// </summary>
/// <param name="database">The database that holds the collections.</param>
[Experimental(MongoDbConstants.Diagnostics.ExperimentalId)]
public class MongoDbStoreFactory(IMongoDatabase database) : SemdisStoreFactoryBase
{
    private readonly IMongoDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    /// <inheritdoc/>
    /// <remarks>No size limits (use time to live and <c>CompactAsync</c>) and no in-memory component overrides.</remarks>
    public override StoreCapabilities Capabilities => StoreCapabilities.Baseline | StoreCapabilities.Tags | StoreCapabilities.TimeToLive | StoreCapabilities.Sources | StoreCapabilities.TenantRemoval;

    /// <inheritdoc/>
    protected override ISemdisStore CreateStore(StoreCreationContext context) => new MongoDbStore(_database, context);
}
