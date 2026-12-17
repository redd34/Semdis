using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;

namespace Semdis.Abstractions.Caching;

/// <summary>Convenience overloads for <see cref="ISemdisScopedCache"/>.</summary>
public static class SemdisScopedCacheExtensions
{
    /// <summary>
    /// Returns the cached answer or computes and stores it, with a factory that needs no state.
    /// An extension rather than an interface member so existing implementers keep compiling; it allocates only the delegate the caller passes.
    /// </summary>
    /// <param name="cache">The scoped cache.</param>
    /// <param name="question">The question.</param>
    /// <param name="factory">Computes the answer on a miss.</param>
    /// <param name="options">Optional per-entry settings.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The answer.</returns>
    public static ValueTask<CachedResponse> GetOrCreateAsync(
        this ISemdisScopedCache cache,
        string question,
        Func<CancellationToken, ValueTask<CachedResponse>> factory,
        CacheEntryOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(factory);
        return cache.GetOrCreateAsync(question, factory, static (f, ct) => f(ct), options, cancellationToken);
    }
}
