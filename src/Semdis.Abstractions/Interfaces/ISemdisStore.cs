using System.Globalization;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Constants;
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

    /// <summary>Finds the most similar entries whose similarity is at least <paramref name="threshold"/>, best first.</summary>
    /// <remarks>
    /// <para>
    /// Every result is a semantic hit on another live entry of the scope, and passed every check that <see cref="FindSimilarAsync"/> makes.
    /// </para>
    /// <para>
    /// With a threshold below <see cref="SimilarityThreshold"/> some results can be near misses: they tell how close the cache came and are not
    /// answers. Compare <see cref="CacheLookupResult.Similarity"/> with <see cref="SimilarityThreshold"/> before you use one.
    /// </para>
    /// <para>
    /// A store may return fewer results than there are. The default implementation returns the result of <see cref="FindSimilarAsync"/> alone, so
    /// a decorator that does not pass this call on still makes its own checks, and hides the other candidates.
    /// </para>
    /// </remarks>
    /// <param name="scope">The partition.</param>
    /// <param name="embedding">The query embedding.</param>
    /// <param name="count">The most entries to return, at least <c>1</c>. Ask for a few: each one can cost as much as a lookup.</param>
    /// <param name="threshold">The inclusive minimum similarity, greater than <c>0</c> and at most <c>1</c>; <see langword="null"/> uses <see cref="SimilarityThreshold"/>.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The hits, or an empty list.</returns>
    async ValueTask<IReadOnlyList<CacheLookupResult>> FindCandidatesAsync(CacheScope scope, ReadOnlyMemory<float> embedding, int count, float? threshold = null, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        CacheLookupResult best = await FindSimilarAsync(scope, embedding, threshold, cancellationToken).ConfigureAwait(false);
        return best.IsHit ? [best] : [];
    }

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

    /// <summary>
    /// Removes every entry of a tenant, over all its scopes, and changes the version of each of these scopes, also of one that holds no
    /// entries. So an answer that was being computed when the call began is refused, if its write carries the version it read.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When this returns, no entry that was stored before the call can be read. Lookups that run during the call can still find some. When it
    /// throws, a part of the entries can be gone and the rest can still be read: call it again.
    /// </para>
    /// <para>
    /// An entry that does not say whose it is, because a version without this method stored it, is removed too, whoever it belongs to.
    /// </para>
    /// <para>
    /// The default implementation throws <see cref="NotSupportedException"/>, so a store that cannot do this, or a decorator that does not
    /// pass the call on, never looks like one that found nothing.
    /// </para>
    /// </remarks>
    /// <param name="tenantId">The tenant, exactly as it was given in <see cref="CacheScope.TenantId"/>.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number removed, expired entries included. <c>0</c> is also the answer for a tenant id that nobody used, so it can mean a wrong id.</returns>
    /// <exception cref="NotSupportedException">The store does not support it: its factory does not report <c>StoreCapabilities.TenantRemoval</c>.</exception>
    /// <exception cref="InvalidOperationException">The table of the store was made by an earlier version and could not be upgraded. Nothing was removed.</exception>
    ValueTask<int> RemoveTenantAsync(string tenantId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(string.Format(CultureInfo.InvariantCulture, AbstractionsConstants.Messages.TenantRemovalNotSupported, GetType().Name));

    /// <summary>Removes expired entries and compacts internal structures.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number of expired entries removed.</returns>
    ValueTask<int> CompactAsync(CancellationToken cancellationToken = default);
}
