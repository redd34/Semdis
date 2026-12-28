using System.Diagnostics.CodeAnalysis;
using Qdrant.Client;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Storage.Qdrant.Constants;

namespace Semdis.Storage.Qdrant;

/// <summary>
/// Creates a <see cref="QdrantStore"/> for each named cache, all on one <see cref="QdrantClient"/>. The factory never disposes the
/// client. With dependency injection, register a <see cref="QdrantClient"/> and select the store with
/// <c>UseStore&lt;QdrantStoreFactory&gt;()</c>; the container supplies the client (and a <see cref="QdrantStoreOptions"/>, if one is registered).
/// A cache name must be able to name a collection: see the remarks of <see cref="QdrantStore"/>.
/// </summary>
/// <param name="client">The client the stores call Qdrant with.</param>
/// <param name="options">The collection options, or <see langword="null"/> for the defaults.</param>
[Experimental(QdrantConstants.ExperimentalId)]
public class QdrantStoreFactory(QdrantClient client, QdrantStoreOptions? options = null) : SemdisStoreFactoryBase
{
    private readonly QdrantClient _client = client ?? throw new ArgumentNullException(nameof(client));

    /// <inheritdoc/>
    /// <remarks>No size limits (use time to live and <c>CompactAsync</c>) and no in-memory component overrides.</remarks>
    public override StoreCapabilities Capabilities => StoreCapabilities.Baseline | StoreCapabilities.Tags | StoreCapabilities.TimeToLive | StoreCapabilities.Sources | StoreCapabilities.TenantRemoval;

    /// <inheritdoc/>
    protected override ISemdisStore CreateStore(StoreCreationContext context) => new QdrantStore(_client, context, options);
}
