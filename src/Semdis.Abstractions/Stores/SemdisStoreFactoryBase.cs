using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Interfaces;

namespace Semdis.Abstractions.Stores;

/// <summary>Template for a store factory: checks the context, calls <see cref="CreateStore"/> and checks the result. Derive from it instead of implementing <see cref="ISemdisStoreFactory"/> directly.</summary>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public abstract class SemdisStoreFactoryBase : ISemdisStoreFactory
{
    /// <inheritdoc/>
    public abstract StoreCapabilities Capabilities { get; }

    /// <inheritdoc/>
    public virtual ISemdisStore Create(StoreCreationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return CreateStore(context)
            ?? throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, AbstractionsConstants.Messages.StoreFactoryReturnedNull, GetType().Name, context.CacheName));
    }

    /// <summary>Builds the store for one cache.</summary>
    /// <param name="context">The creation context. Never <see langword="null"/>.</param>
    /// <returns>The store.</returns>
    protected abstract ISemdisStore CreateStore(StoreCreationContext context);
}
