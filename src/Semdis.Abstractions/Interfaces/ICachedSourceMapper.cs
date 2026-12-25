using Semdis.Abstractions.Results;

namespace Semdis.Abstractions.Interfaces;

/// <summary>Turns a document of the application, such as a search result, into the source that a cache saves.</summary>
/// <typeparam name="T">The application's type.</typeparam>
public interface ICachedSourceMapper<in T>
{
    /// <summary>Maps one document. Fill in all you know: the cache saves only the parts that its settings allow.</summary>
    /// <param name="document">The document.</param>
    /// <returns>The source. Its id is what <see cref="ISemdisScopedCache.RemoveBySourceAsync"/> takes, so use the id of the document, not of a part of it.</returns>
    CachedSource Map(T document);
}
