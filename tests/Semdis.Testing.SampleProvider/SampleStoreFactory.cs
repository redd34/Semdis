using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;

namespace Semdis.Testing.SampleProvider;

/// <summary>Creates a <see cref="SampleStore"/> per cache. It keeps tags, expiry, sources and tenants, and has no size limits and no in-memory components.</summary>
/// <param name="database">Where the data is, or <see langword="null"/> for a database of this factory's own.</param>
public class SampleStoreFactory(SampleDatabase? database = null) : SemdisStoreFactoryBase
{
    private readonly SampleDatabase _database = database ?? new SampleDatabase();

    /// <inheritdoc/>
    public override StoreCapabilities Capabilities => StoreCapabilities.Baseline | StoreCapabilities.Tags | StoreCapabilities.TimeToLive | StoreCapabilities.Sources | StoreCapabilities.TenantRemoval;

    /// <inheritdoc/>
    protected override ISemdisStore CreateStore(StoreCreationContext context) => new SampleStore(_database, context);
}
