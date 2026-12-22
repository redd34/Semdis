using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;

namespace Semdis.Telemetry;

/// <summary>Wraps every store in a <see cref="MeteredStore"/>. Registered by <c>AddMetrics()</c>.</summary>
public class MetricsStoreDecorator : ISemdisStoreDecorator
{
    /// <inheritdoc/>
    public virtual ISemdisStore Decorate(StoreCreationContext context, StoreCapabilities capabilities, ISemdisStore store)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new MeteredStore(store, context.CacheName, capabilities, context.Settings);
    }
}
