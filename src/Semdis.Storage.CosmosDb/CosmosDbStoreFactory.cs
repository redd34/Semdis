using System.Diagnostics.CodeAnalysis;
using Microsoft.Azure.Cosmos;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Storage.CosmosDb.Constants;

namespace Semdis.Storage.CosmosDb;

/// <summary>
/// Creates a <see cref="CosmosDbStore"/> for each named cache, all on one <see cref="CosmosClient"/>. The factory never disposes the
/// client. With dependency injection, register a <see cref="CosmosClient"/> and select the store with
/// <c>UseStore&lt;CosmosDbStoreFactory&gt;()</c>; the container supplies the client (and a <see cref="CosmosDbStoreOptions"/>, if one is
/// registered).
/// </summary>
/// <param name="client">The client the stores use.</param>
/// <param name="options">The container options, or <see langword="null"/> for the defaults.</param>
[Experimental(CosmosDbConstants.ExperimentalId)]
public class CosmosDbStoreFactory(CosmosClient client, CosmosDbStoreOptions? options = null) : SemdisStoreFactoryBase
{
    private readonly CosmosClient _client = client ?? throw new ArgumentNullException(nameof(client));

    /// <inheritdoc/>
    /// <remarks>No size limits (use time to live and <c>CompactAsync</c>) and no in-memory component overrides.</remarks>
    public override StoreCapabilities Capabilities => StoreCapabilities.Baseline | StoreCapabilities.Tags | StoreCapabilities.TimeToLive | StoreCapabilities.Sources | StoreCapabilities.TenantRemoval;

    /// <inheritdoc/>
    protected override ISemdisStore CreateStore(StoreCreationContext context) => new CosmosDbStore(_client, context, options);
}
