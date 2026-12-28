using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Results;

namespace Semdis.Abstractions.Interfaces;

/// <summary>A cache handle bound to one scope: the Redis-style async verbs.</summary>
public interface ISemdisScopedCache
{
    /// <summary>Gets the scope's invalidation token.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The version token.</returns>
    ValueTask<long> GetScopeVersionAsync(CancellationToken cancellationToken = default);

    /// <summary>Looks up a question: exact first, then one embedding and a semantic lookup.</summary>
    /// <param name="question">The question.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A hit or a miss.</returns>
    ValueTask<CacheLookupResult> GetAsync(string question, CancellationToken cancellationToken = default);

    /// <summary>Stores an answer. Reads the scope version first unless <see cref="CacheEntryOptions.ExpectedScopeVersion"/> is supplied. A store failure is thrown.</summary>
    /// <param name="question">The question.</param>
    /// <param name="response">The answer.</param>
    /// <param name="options">Optional per-entry settings.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The entry, or <see langword="null"/> when rejected.</returns>
    ValueTask<CacheEntry?> SetAsync(string question, CachedResponse response, CacheEntryOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Stores many answers, for example known questions before the first user asks. The questions are embedded in batches.</summary>
    /// <remarks>
    /// Everything is checked before the first embedding, so invalid input stores nothing. A refused entry is reported and the others go on. A
    /// failure of the store or the embedder is thrown, and what was stored before it stays: run the same load again, because a question that is
    /// there already is replaced. The scope version is read once, at the start, so an invalidation during the load refuses the rest. Entries that
    /// the chat middleware reads live in scopes of its own, so this cannot load them.
    /// </remarks>
    /// <param name="seeds">The answers with their questions.</param>
    /// <param name="cancellationToken">A cancellation token. What was stored before the cancellation stays.</param>
    /// <returns>How many entries were stored, and which were refused.</returns>
    /// <exception cref="ArgumentException">A seed has no answer or no question, a question is empty or only white space, or its options are invalid.</exception>
    ValueTask<CacheSeedResult> SetManyAsync(IReadOnlyCollection<CacheSeed> seeds, CancellationToken cancellationToken = default);

    /// <summary>Returns the cached answer or computes and stores it. A miss embeds exactly once.</summary>
    /// <remarks>
    /// Once <paramref name="factory"/> has returned, its answer is always returned: storing it does not observe
    /// <paramref name="cancellationToken"/>, and a store failure (other than a fatal one such as <see cref="OutOfMemoryException"/>)
    /// is not thrown, so the answer is simply not cached. A cache failure before that is a miss: when the scope version, a lookup or the embedding
    /// fails, the factory runs, its answer is returned, and nothing is stored. A setting of the cache can make it throw instead. Always thrown are
    /// cancellation by the caller, what the factory throws, and an <see cref="ArgumentException"/> of the exact lookup, such as for a question of
    /// only white space.
    /// The scope version is read before any other store call, unless <see cref="CacheEntryOptions.ExpectedScopeVersion"/> is supplied.
    /// </remarks>
    /// <typeparam name="TState">The factory state, passed to avoid a closure.</typeparam>
    /// <param name="question">The question.</param>
    /// <param name="state">The factory state.</param>
    /// <param name="factory">Computes the answer on a miss.</param>
    /// <param name="options">Optional per-entry settings.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The answer.</returns>
    ValueTask<CachedResponse> GetOrCreateAsync<TState>(
        string question,
        TState state,
        Func<TState, CancellationToken, ValueTask<CachedResponse>> factory,
        CacheEntryOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>Removes an entry of this scope. An entry of another scope is left alone and its scope version does not change.</summary>
    /// <param name="entryId">The entry id.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns><see langword="true"/> when removed; <see langword="false"/> when no entry with that id exists in this scope.</returns>
    ValueTask<bool> RemoveAsync(Guid entryId, CancellationToken cancellationToken = default);

    /// <summary>Removes the entries that carry a tag.</summary>
    /// <param name="tag">The tag.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number removed.</returns>
    ValueTask<int> RemoveByTagAsync(string tag, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the entries of this scope whose answer came from a document, for example because the document changed or was withdrawn. An answer
    /// that is being computed while this runs is not saved, whatever it came from.
    /// </summary>
    /// <param name="sourceId">The document's <see cref="CachedSource.Id"/>.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number removed.</returns>
    /// <exception cref="InvalidOperationException">The cache does not save sources, or its settings do not allow removal by source.</exception>
    ValueTask<int> RemoveBySourceAsync(string sourceId, CancellationToken cancellationToken = default);

    /// <summary>Removes every entry in the scope and invalidates in-flight stores.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number removed.</returns>
    ValueTask<int> InvalidateScopeAsync(CancellationToken cancellationToken = default);
}
