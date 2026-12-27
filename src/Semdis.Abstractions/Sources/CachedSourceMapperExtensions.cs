using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;

namespace Semdis.Abstractions.Sources;

/// <summary>Extension methods for <see cref="ICachedSourceMapper{T}"/>.</summary>
public static class CachedSourceMapperExtensions
{
    /// <summary>Maps several documents, in their order.</summary>
    /// <typeparam name="T">The application's type.</typeparam>
    /// <param name="mapper">The mapper.</param>
    /// <param name="documents">The documents.</param>
    /// <returns>One source for each document.</returns>
    public static IReadOnlyList<CachedSource> MapAll<T>(this ICachedSourceMapper<T> mapper, IEnumerable<T> documents)
    {
        ArgumentNullException.ThrowIfNull(mapper);
        ArgumentNullException.ThrowIfNull(documents);
        return [.. documents.Select(mapper.Map)];
    }
}
