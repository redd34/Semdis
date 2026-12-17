using Semdis.Abstractions.Interfaces;

namespace Semdis.Interfaces;

/// <summary>Creates the registered caches from the container.</summary>
public interface ISemdisCacheFactory
{
    /// <summary>Creates the cache registered under <paramref name="name"/>.</summary>
    /// <param name="services">The container.</param>
    /// <param name="name">The cache name.</param>
    /// <returns>The cache.</returns>
    ISemdisCache Create(IServiceProvider services, string name);

    /// <summary>Resolves the cache for an unkeyed request: the only cache, or the one named <c>default</c>.</summary>
    /// <param name="services">The container.</param>
    /// <returns>The cache.</returns>
    ISemdisCache ResolveUnkeyed(IServiceProvider services);
}
