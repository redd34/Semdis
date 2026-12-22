using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Stores;

namespace Semdis.Abstractions.Interfaces;

/// <summary>Wraps the <see cref="ISemdisStore"/> of each cache right after it is created, for example to measure it.</summary>
/// <remarks>
/// Register one with dependency injection. Every cache of the container gets it, whatever store the cache uses. Several decorators apply in
/// registration order, so the last one registered is the outermost.
/// </remarks>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public interface ISemdisStoreDecorator
{
    /// <summary>Wraps the store of one cache.</summary>
    /// <param name="context">What the store was created from: the cache name, settings, embedder identity, services and clock.</param>
    /// <param name="capabilities">What the store supports, as reported by its factory.</param>
    /// <param name="store">The store, or the result of the decorator before this one.</param>
    /// <returns>The store the cache uses. Return <paramref name="store"/> to leave it as it is.</returns>
    ISemdisStore Decorate(StoreCreationContext context, StoreCapabilities capabilities, ISemdisStore store);
}
