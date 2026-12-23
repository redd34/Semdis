using Amazon.DynamoDBv2;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;

namespace Semdis.Storage.DynamoDb;

/// <summary>
/// Creates a <see cref="DynamoDbStore"/> for each named cache, all in one table. The factory never disposes the client. With dependency
/// injection, register an <see cref="IAmazonDynamoDB"/> and select the store with <c>UseStore&lt;DynamoDbStoreFactory&gt;()</c>; the
/// container supplies the client (and a <see cref="DynamoDbStoreOptions"/>, if one is registered).
/// </summary>
/// <param name="client">The client the stores call DynamoDB with.</param>
/// <param name="options">The table options, or <see langword="null"/> for the defaults.</param>
public class DynamoDbStoreFactory(IAmazonDynamoDB client, DynamoDbStoreOptions? options = null) : SemdisStoreFactoryBase
{
    private readonly IAmazonDynamoDB _client = client ?? throw new ArgumentNullException(nameof(client));

    /// <inheritdoc/>
    /// <remarks>No size limits (use time to live and <c>CompactAsync</c>) and no in-memory component overrides.</remarks>
    public override StoreCapabilities Capabilities => StoreCapabilities.Baseline | StoreCapabilities.Tags | StoreCapabilities.TimeToLive;

    /// <inheritdoc/>
    protected override ISemdisStore CreateStore(StoreCreationContext context) => new DynamoDbStore(_client, context, options);
}
