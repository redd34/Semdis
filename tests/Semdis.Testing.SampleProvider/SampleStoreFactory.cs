using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;

namespace Semdis.Testing.SampleProvider;

/// <summary>Creates a <see cref="SampleStore"/> per cache. It keeps tags and expiry, and has no size limits and no in-memory components.</summary>
public class SampleStoreFactory : SemdisStoreFactoryBase
{
    /// <inheritdoc/>
    public override StoreCapabilities Capabilities => StoreCapabilities.Baseline | StoreCapabilities.Tags | StoreCapabilities.TimeToLive;

    /// <inheritdoc/>
    protected override ISemdisStore CreateStore(StoreCreationContext context) => new SampleStore(context.Settings, context.TimeProvider);
}
