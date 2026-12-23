using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Concurrency;

namespace Semdis;

/// <summary>A cache handle bound to one scope. Captures the scope version before any awaited work.</summary>
/// <param name="owner">The cache that created this handle.</param>
/// <param name="scope">The scope the handle is bound to.</param>
public class SemdisScopedCache(SemdisCache owner, CacheScope scope) : ISemdisScopedCache
{
    private readonly ISemdisStore _store = owner.Store;
    private readonly IEmbedder _embedder = owner.Embedder;
    private readonly SharedCalls? _sharedCalls = owner.SharedCalls;

    /// <inheritdoc/>
    public ValueTask<long> GetScopeVersionAsync(CancellationToken cancellationToken = default) => _store.GetScopeVersionAsync(scope, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<CacheLookupResult> GetAsync(string question, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(question);
        cancellationToken.ThrowIfCancellationRequested();
        ValueTask<CacheLookupResult> pending = _store.FindExactAsync(scope, question, cancellationToken);
        if (!pending.IsCompletedSuccessfully)
        {
            return GetAfterExactAsync(pending, question, cancellationToken);
        }

        // A store that completes synchronously (the in-memory one) keeps an exact hit free of allocations.
#pragma warning disable VSTHRD103 // The task already completed successfully (checked above), so Result does not block.
        CacheLookupResult exact = pending.Result;
#pragma warning restore VSTHRD103
        return exact.IsHit ? new ValueTask<CacheLookupResult>(exact) : GetSimilarAsync(question, cancellationToken);
    }

    /// <inheritdoc/>
    public async ValueTask<CacheEntry?> SetAsync(string question, CachedResponse response, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(question);
        ArgumentNullException.ThrowIfNull(response);
        options?.Validate(nameof(options)); // before the embedding, so invalid options cost nothing
        cancellationToken.ThrowIfCancellationRequested();
        long version = await ScopeVersionAsync(options, cancellationToken).ConfigureAwait(false);
        ReadOnlyMemory<float> vector = await _embedder.EmbedAsync(question, cancellationToken).ConfigureAwait(false);
        StoreResult result = await _store.TryStoreAsync(scope, question, response, vector, StoredOptions(options, version), cancellationToken).ConfigureAwait(false);
        return result.Entry;
    }

    /// <inheritdoc/>
    public async ValueTask<CachedResponse> GetOrCreateAsync<TState>(
        string question,
        TState state,
        Func<TState, CancellationToken, ValueTask<CachedResponse>> factory,
        CacheEntryOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(question);
        ArgumentNullException.ThrowIfNull(factory);
        options?.Validate(nameof(options)); // before the embedding and the factory, so a paid answer is never lost to bad options
        cancellationToken.ThrowIfCancellationRequested();

        // Read first, before any other work, so a late answer cannot resurrect invalidated data.
        long version = await ScopeVersionAsync(options, cancellationToken).ConfigureAwait(false);
        CacheLookupResult exact = await _store.FindExactAsync(scope, question, cancellationToken).ConfigureAwait(false);
        if (exact.IsHit)
        {
            return exact.Entry.Response;
        }

        return _sharedCalls is null
            ? await CreateAsync(question, state, factory, options, version, shared: null, cancellationToken).ConfigureAwait(false)
            : await CreateSharedAsync(_sharedCalls, question, state, factory, options, version, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public ValueTask<bool> RemoveAsync(Guid entryId, CancellationToken cancellationToken = default) => _store.RemoveAsync(scope, entryId, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<int> RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) => _store.RemoveByTagAsync(scope, tag, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<int> InvalidateScopeAsync(CancellationToken cancellationToken = default) => _store.RemoveScopeAsync(scope, cancellationToken);

    // Its own method, so that the closure is allocated only for a miss that may be shared. A call that starts just after an identical one ended
    // normally finds that answer in its semantic lookup, so it needs no second exact one.
    private Task<CachedResponse> CreateSharedAsync<TState>(SharedCalls sharedCalls, string question, TState state, Func<TState, CancellationToken, ValueTask<CachedResponse>> factory, CacheEntryOptions? options, long version, CancellationToken cancellationToken) =>
        sharedCalls.JoinAsync(scope, question, version, call => CreateAsync(question, state, factory, options, version, call, call.Token), cancellationToken);

    // What is left after an exact miss: embed, look for a similar question, and only then call the factory and store its answer.
    private async Task<CachedResponse> CreateAsync<TState>(string question, TState state, Func<TState, CancellationToken, ValueTask<CachedResponse>> factory, CacheEntryOptions? options, long version, SharedCalls.Call? shared, CancellationToken cancellationToken)
    {
        ReadOnlyMemory<float> vector = await _embedder.EmbedAsync(question, cancellationToken).ConfigureAwait(false);
        CacheLookupResult similar = await _store.FindSimilarAsync(scope, vector, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (similar.IsHit)
        {
            return similar.Entry.Response;
        }

        CachedResponse response = await factory(state, cancellationToken).ConfigureAwait(false);
        shared?.IsPaid = true;

        // The answer is paid for: from here on it is always returned. Storing it ignores the caller's cancellation, and a store
        // failure only means the answer is not cached. Reuses the vector: a miss embeds exactly once.
        try
        {
            await _store.TryStoreAsync(scope, question, response, vector, StoredOptions(options, version), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or InsufficientExecutionStackException))
        {
            // Deliberately ignored; see ISemdisScopedCache.GetOrCreateAsync.
        }

        return response;
    }

    private async ValueTask<CacheLookupResult> GetAfterExactAsync(ValueTask<CacheLookupResult> pending, string question, CancellationToken cancellationToken)
    {
        CacheLookupResult exact = await pending.ConfigureAwait(false);
        return exact.IsHit ? exact : await GetSimilarAsync(question, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<CacheLookupResult> GetSimilarAsync(string question, CancellationToken cancellationToken)
    {
        ReadOnlyMemory<float> vector = await _embedder.EmbedAsync(question, cancellationToken).ConfigureAwait(false);
        return await _store.FindSimilarAsync(scope, vector, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    // A version the caller supplied is used as it is, so the store is not asked again.
    private ValueTask<long> ScopeVersionAsync(CacheEntryOptions? options, CancellationToken cancellationToken) =>
        options?.ExpectedScopeVersion is { } supplied ? new ValueTask<long>(supplied) : _store.GetScopeVersionAsync(scope, cancellationToken);

    private static CacheEntryOptions StoredOptions(CacheEntryOptions? options, long version) => new()
    {
        TimeToLive = options?.TimeToLive,
        Tags = options?.Tags,
        ExpectedScopeVersion = version,
    };
}
