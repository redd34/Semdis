using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Abstractions.Interfaces;

/// <summary>The synchronous, span-based cache engine contract. Callers supply embeddings.</summary>
public interface ISemdisStore
{
    /// <summary>Gets the default minimum cosine similarity for semantic lookups.</summary>
    float SimilarityThreshold { get; }

    /// <summary>Gets the number of entries held, including expired entries not yet removed.</summary>
    int Count { get; }

    /// <summary>Gets the estimated bytes held.</summary>
    long EstimatedBytes { get; }

    /// <summary>Stores an answer; throws when it is too large.</summary>
    /// <param name="scope">The partition.</param>
    /// <param name="question">The question text.</param>
    /// <param name="response">The answer.</param>
    /// <param name="embedding">The question embedding.</param>
    /// <param name="options">Optional per-entry settings.</param>
    /// <returns>The new entry.</returns>
    CacheEntry Store(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null);

    /// <summary>Stores an answer and reports rejections as a result.</summary>
    /// <param name="scope">The partition.</param>
    /// <param name="question">The question text.</param>
    /// <param name="response">The answer.</param>
    /// <param name="embedding">The question embedding.</param>
    /// <param name="options">Optional per-entry settings.</param>
    /// <returns>What happened.</returns>
    StoreResult TryStore(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null);

    /// <summary>Finds an entry by question text.</summary>
    /// <param name="scope">The partition.</param>
    /// <param name="question">The question text.</param>
    /// <returns>A hit or a miss.</returns>
    CacheLookupResult FindExact(CacheScope scope, string question);

    /// <summary>Finds the most similar entry using the default threshold.</summary>
    /// <param name="scope">The partition.</param>
    /// <param name="embedding">The query embedding.</param>
    /// <returns>A hit or a miss.</returns>
    CacheLookupResult FindSimilar(CacheScope scope, ReadOnlySpan<float> embedding);

    /// <summary>Finds the most similar entry using <paramref name="threshold"/>.</summary>
    /// <param name="scope">The partition.</param>
    /// <param name="embedding">The query embedding.</param>
    /// <param name="threshold">The inclusive minimum similarity.</param>
    /// <returns>A hit or a miss.</returns>
    CacheLookupResult FindSimilar(CacheScope scope, ReadOnlySpan<float> embedding, float threshold);

    /// <summary>Gets the scope's invalidation token.</summary>
    /// <param name="scope">The scope.</param>
    /// <returns>The version token.</returns>
    long GetScopeVersion(CacheScope scope);

    /// <summary>Removes one entry, whatever its scope. This is a store-wide admin operation; code acting for one scope uses <see cref="Remove(CacheScope, Guid)"/>.</summary>
    /// <param name="entryId">The entry id.</param>
    /// <returns><see langword="true"/> when removed.</returns>
    bool Remove(Guid entryId);

    /// <summary>
    /// Removes one entry only if it belongs to <paramref name="scope"/>. When the entry belongs to another scope, or does not
    /// exist, nothing changes (no scope version moves) and the result is <see langword="false"/>.
    /// </summary>
    /// <param name="scope">The scope the entry must belong to.</param>
    /// <param name="entryId">The entry id.</param>
    /// <returns><see langword="true"/> when removed.</returns>
    bool Remove(CacheScope scope, Guid entryId);

    /// <summary>Removes every entry of a scope.</summary>
    /// <param name="scope">The scope.</param>
    /// <returns>The number removed.</returns>
    int RemoveScope(CacheScope scope);

    /// <summary>Removes the entries of a scope that carry a tag.</summary>
    /// <param name="scope">The scope.</param>
    /// <param name="tag">The tag.</param>
    /// <returns>The number removed.</returns>
    int RemoveByTag(CacheScope scope, string tag);

    /// <summary>Removes expired entries and compacts internal structures.</summary>
    /// <returns>The number of expired entries removed.</returns>
    int Compact();
}
