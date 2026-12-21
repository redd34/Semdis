using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Abstractions.Interfaces;

/// <summary>
/// The asynchronous cache store contract. Callers supply embeddings. Every operation takes a cancellation token, so a store
/// backed by a network database never has to block a thread; an in-memory store completes synchronously.
/// </summary>
/// <remarks>
/// Use <see cref="Embeddings.EmbeddingValidator"/> to check embeddings and <see cref="Matching.QuestionNormalizerFactory"/> to
/// build exact-match keys, so every store rejects the same vectors and matches the same questions.
/// </remarks>
public interface ISemdisStore
{
    /// <summary>Gets the default minimum cosine similarity for semantic lookups.</summary>
    float SimilarityThreshold { get; }

    /// <summary>Gets what the store holds. A remote store may return approximations.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The entry count and estimated bytes.</returns>
    ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default);

    /// <summary>Stores an answer; throws when it is too large.</summary>
    /// <param name="scope">The partition.</param>
    /// <param name="question">The question text.</param>
    /// <param name="response">The answer.</param>
    /// <param name="embedding">The question embedding.</param>
    /// <param name="options">Optional per-entry settings.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The new entry.</returns>
    ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Stores an answer and reports rejections as a result.</summary>
    /// <param name="scope">The partition.</param>
    /// <param name="question">The question text.</param>
    /// <param name="response">The answer.</param>
    /// <param name="embedding">The question embedding.</param>
    /// <param name="options">Optional per-entry settings.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>What happened.</returns>
    ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Finds an entry by question text.</summary>
    /// <param name="scope">The partition.</param>
    /// <param name="question">The question text.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A hit or a miss.</returns>
    ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default);

    /// <summary>Finds the most similar entry whose similarity is at least <paramref name="threshold"/>.</summary>
    /// <param name="scope">The partition.</param>
    /// <param name="embedding">The query embedding.</param>
    /// <param name="threshold">The inclusive minimum similarity, greater than <c>0</c> and at most <c>1</c>; <see langword="null"/> uses <see cref="SimilarityThreshold"/>.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A hit or a miss.</returns>
    ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default);

    /// <summary>Gets the scope's invalidation token.</summary>
    /// <param name="scope">The scope.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The version token.</returns>
    ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes one entry only if it belongs to <paramref name="scope"/>. When the entry belongs to another scope, or does not
    /// exist, nothing changes (no scope version moves) and the result is <see langword="false"/>.
    /// </summary>
    /// <param name="scope">The scope the entry must belong to.</param>
    /// <param name="entryId">The entry id.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns><see langword="true"/> when removed.</returns>
    ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default);

    /// <summary>Removes every entry of a scope.</summary>
    /// <param name="scope">The scope.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number removed.</returns>
    ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default);

    /// <summary>Removes the entries of a scope that carry a tag.</summary>
    /// <param name="scope">The scope.</param>
    /// <param name="tag">The tag.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number removed.</returns>
    ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default);

    /// <summary>Removes expired entries and compacts internal structures.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number of expired entries removed.</returns>
    ValueTask<int> CompactAsync(CancellationToken cancellationToken = default);
}
