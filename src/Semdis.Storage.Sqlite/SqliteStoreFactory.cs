using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Storage.Sqlite.Constants;

namespace Semdis.Storage.Sqlite;

/// <summary>
/// Creates a <see cref="SqliteStore"/> for each named cache, all in one database file. Each cache has tables of its own.
/// </summary>
/// <param name="connectionString">A Microsoft.Data.Sqlite connection string that names a database file, such as <c>Data Source=semdis.db</c>.</param>
[Experimental(SqliteConstants.ExperimentalId)]
public class SqliteStoreFactory(string connectionString) : SemdisStoreFactoryBase
{
    private readonly string _connectionString = Required(connectionString);

    /// <inheritdoc/>
    /// <remarks>No size limits (use time to live and <c>CompactAsync</c>) and no in-memory component overrides.</remarks>
    public override StoreCapabilities Capabilities => StoreCapabilities.Baseline | StoreCapabilities.Tags | StoreCapabilities.TimeToLive | StoreCapabilities.Sources | StoreCapabilities.TenantRemoval;

    /// <inheritdoc/>
    protected override ISemdisStore CreateStore(StoreCreationContext context) => new SqliteStore(_connectionString, context);

    private static string Required(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return connectionString;
    }
}
