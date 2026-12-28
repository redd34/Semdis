using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;

namespace Semdis.Abstractions.Caching;

/// <summary>An answer to load with <see cref="ISemdisScopedCache.SetManyAsync"/>, and the ways people ask for it.</summary>
/// <param name="Questions">One or more phrasings. Each becomes an entry of its own, with the same answer, and counts against the limits of the cache.</param>
/// <param name="Response">The answer.</param>
public sealed record CacheSeed(IReadOnlyList<string> Questions, CachedResponse Response)
{
    /// <summary>Initializes a new instance of the <see cref="CacheSeed"/> class with one phrasing.</summary>
    /// <param name="question">The question.</param>
    /// <param name="response">The answer.</param>
    public CacheSeed(string question, CachedResponse response)
        : this([question], response)
    {
    }

    /// <summary>Gets the settings of the entries. A shared tag lets you remove all phrasings together.</summary>
    public CacheEntryOptions? Options { get; init; }
}
