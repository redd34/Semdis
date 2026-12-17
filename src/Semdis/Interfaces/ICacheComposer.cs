using Semdis.Composition;

namespace Semdis.Interfaces;

/// <summary>The composition root that turns a build context into a cache.</summary>
public interface ICacheComposer
{
    /// <summary>Composes a cache.</summary>
    /// <param name="context">Everything the composition needs.</param>
    /// <returns>The cache.</returns>
    SemdisCache Compose(CacheBuildContext context);
}
