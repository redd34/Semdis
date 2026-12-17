using Semdis.Abstractions.Scoping;

namespace Semdis.Abstractions.Interfaces;

/// <summary>A named cache with an embedding model. Use <see cref="ForScope"/> to get a scoped handle.</summary>
public interface ISemdisCache
{
    /// <summary>Gets the cache name.</summary>
    string Name { get; }

    /// <summary>Gets a handle bound to <paramref name="scope"/>. Handles are cheap and interchangeable: the cache remembers a bounded number of them (so repeated calls for the same scope normally return the same instance), and past that bound it returns a new handle per call. Do not rely on reference equality.</summary>
    /// <param name="scope">The scope.</param>
    /// <returns>The handle.</returns>
    ISemdisScopedCache ForScope(SemdisScope scope);

    /// <summary>Removes expired entries and compacts internal structures.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number of expired entries removed.</returns>
    ValueTask<int> CompactAsync(CancellationToken cancellationToken = default);
}
