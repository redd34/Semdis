using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Interfaces;
using Semdis.Composition;
using Semdis.Constants;

namespace Semdis.Interfaces;

/// <summary>Wraps the <see cref="IEmbedder"/> of each cache right after it is resolved. The counterpart of <see cref="ISemdisStoreDecorator"/>.</summary>
/// <remarks>
/// Register one with dependency injection. Every cache of the container gets it, whatever embedder the cache uses. Several decorators apply in
/// registration order, so the last one registered is the outermost.
/// </remarks>
[Experimental(SemdisConstants.Diagnostics.ExperimentalId)]
public interface IEmbedderDecorator
{
    /// <summary>Wraps the embedder of one cache.</summary>
    /// <param name="context">The cache name, options, services and clock.</param>
    /// <param name="embedder">The embedder, or the result of the decorator before this one.</param>
    /// <returns>The embedder the cache uses. It must have the same identity. Return <paramref name="embedder"/> to leave it as it is.</returns>
    IEmbedder Decorate(ComponentContext context, IEmbedder embedder);
}
