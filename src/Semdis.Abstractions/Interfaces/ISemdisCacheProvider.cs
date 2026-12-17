using System.Diagnostics.CodeAnalysis;

namespace Semdis.Abstractions.Interfaces;

/// <summary>Resolves named caches at run time.</summary>
public interface ISemdisCacheProvider
{
    /// <summary>Gets the registered cache names.</summary>
    IReadOnlyCollection<string> Names { get; }

    /// <summary>Gets a cache by name or throws.</summary>
    /// <param name="name">The cache name.</param>
    /// <returns>The cache.</returns>
    ISemdisCache GetCache(string name);

    /// <summary>Gets a cache by name.</summary>
    /// <param name="name">The cache name.</param>
    /// <param name="cache">The cache when found.</param>
    /// <returns><see langword="true"/> when found.</returns>
    bool TryGetCache(string name, [NotNullWhen(true)] out ISemdisCache? cache);
}
