using Semdis.Abstractions.Interfaces;
using Semdis.Composition;

namespace Semdis.Interfaces;

/// <summary>Finds the embedder of a cache.</summary>
public interface IEmbedderResolver
{
    /// <summary>Resolves the embedder. First match wins; failures name the cache and list what was tried.</summary>
    /// <param name="context">The build context.</param>
    /// <param name="component">The component context handed to custom embedder factories.</param>
    /// <returns>The embedder.</returns>
    IEmbedder Resolve(CacheBuildContext context, ComponentContext component);
}
