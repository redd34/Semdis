using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Stores;

namespace Semdis.Testing.Tests;

/// <summary>A factory for a deliberately broken store. It claims every capability, so the kit skips nothing.</summary>
public class BrokenStoreFactory(Func<StoreCreationContext, ISemdisStore> create, StoreCapabilities? capabilities = null) : SemdisStoreFactoryBase
{
    public override StoreCapabilities Capabilities => capabilities ?? (StoreCapabilities.Baseline
        | StoreCapabilities.Tags
        | StoreCapabilities.TimeToLive
        | StoreCapabilities.SizeLimits | StoreCapabilities.Sources | StoreCapabilities.TenantRemoval
        | StoreCapabilities.ComponentOverrides);

    /// <summary>Wraps the real in-memory store in a broken decorator.</summary>
    public static BrokenStoreFactory Wrapping(Func<ISemdisStore, ISemdisStore> decorate, StoreCapabilities? capabilities = null)
        => new(context => decorate(new InMemoryStoreFactory().Create(context)), capabilities);

    /// <summary>Builds a real in-memory store that never sees the kit's fake clock, so it never expires an entry in the kit's time.</summary>
    public static BrokenStoreFactory IgnoringTheClock()
        => new(context => new InMemoryStoreFactory().Create(context with { TimeProvider = TimeProvider.System }));

    protected override ISemdisStore CreateStore(StoreCreationContext context) => create(context);
}
