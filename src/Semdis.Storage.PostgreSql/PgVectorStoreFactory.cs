using Npgsql;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;

namespace Semdis.Storage.PostgreSql;

/// <summary>
/// Creates a <see cref="PgVectorStore"/> for each named cache, all on one <see cref="NpgsqlDataSource"/>. The factory never disposes the
/// data source. With dependency injection, register an <see cref="NpgsqlDataSource"/> and select the store with
/// <c>UseStore&lt;PgVectorStoreFactory&gt;()</c>; the container supplies the data source (and a <see cref="PgVectorStoreOptions"/>, if one is registered).
/// </summary>
/// <param name="dataSource">The data source the stores borrow connections from.</param>
/// <param name="options">The schema options, or <see langword="null"/> for the defaults.</param>
public class PgVectorStoreFactory(NpgsqlDataSource dataSource, PgVectorStoreOptions? options = null) : SemdisStoreFactoryBase
{
    private readonly NpgsqlDataSource _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    /// <inheritdoc/>
    /// <remarks>No size limits (use time to live and <c>CompactAsync</c>) and no in-memory component overrides.</remarks>
    public override StoreCapabilities Capabilities => StoreCapabilities.Baseline | StoreCapabilities.Tags | StoreCapabilities.TimeToLive | StoreCapabilities.Sources | StoreCapabilities.TenantRemoval;

    /// <inheritdoc/>
    protected override ISemdisStore CreateStore(StoreCreationContext context) => new PgVectorStore(_dataSource, context, options);
}
