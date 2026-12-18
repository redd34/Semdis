using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Stores;

namespace Semdis.Abstractions.Interfaces;

/// <summary>Creates the <see cref="ISemdisStore"/> of each named cache and says what that store can do.</summary>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public interface ISemdisStoreFactory
{
    /// <summary>Gets what the stores of this factory support. It must include <see cref="StoreCapabilities.Baseline"/>.</summary>
    StoreCapabilities Capabilities { get; }

    /// <summary>Creates the store of one cache.</summary>
    /// <param name="context">The cache name, settings, embedder identity, services and clock.</param>
    /// <returns>A new store that this cache owns.</returns>
    ISemdisStore Create(StoreCreationContext context);
}
