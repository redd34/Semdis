using System.Globalization;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Concurrency;
using Semdis.Constants;
using Semdis.Telemetry;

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
        CachedResponse kept = KeptOrThrow(response);
        cancellationToken.ThrowIfCancellationRequested();
        long version = await ScopeVersionAsync(options, cancellationToken).ConfigureAwait(false);
        ReadOnlyMemory<float> vector = await _embedder.EmbedAsync(question, cancellationToken).ConfigureAwait(false);
        StoreResult result = await _store.TryStoreAsync(scope, question, kept, vector, StoredOptions(options, version), cancellationToken).ConfigureAwait(false);
        return result.Entry;
    }

    /// <inheritdoc/>
    public async ValueTask<CacheSeedResult> SetManyAsync(IReadOnlyCollection<CacheSeed> seeds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(seeds);

        // Check every seed before the first embedding, so a mistake in the last one costs nothing.
        var entries = new List<(string Question, CachedResponse Response, CacheEntryOptions? Options)>();
        foreach (CacheSeed seed in seeds)
        {
            if (seed is not { Questions.Count: > 0, Response: not null } || seed.Questions.Any(string.IsNullOrWhiteSpace))
            {
                throw new ArgumentException(SemdisConstants.Messages.SeedIncomplete, nameof(seeds));
            }

            seed.Options?.Validate(nameof(seeds));
            CachedResponse kept = KeptOrThrow(seed.Response);
            entries.AddRange(seed.Questions.Select(question => (question, kept, seed.Options)));
        }

        cancellationToken.ThrowIfCancellationRequested();
        long version = await _store.GetScopeVersionAsync(scope, cancellationToken).ConfigureAwait(false);
        List<CacheSeedRejection> rejected = [];
        foreach ((string Question, CachedResponse Response, CacheEntryOptions? Options)[] batch in entries.Chunk(SemdisConstants.Limits.SeedBatchSize))
        {
            IReadOnlyList<ReadOnlyMemory<float>> vectors = await _embedder.EmbedManyAsync([.. batch.Select(entry => entry.Question)], cancellationToken).ConfigureAwait(false);
            if (vectors.Count != batch.Length)
            {
                // Going on could pair a question with the vector of another one, and serve wrong answers from then on.
                throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.EmbeddingCountMismatch, owner.Name, vectors.Count, batch.Length));
            }

            for (int i = 0; i < batch.Length; i++)
            {
                (string question, CachedResponse response, CacheEntryOptions? options) = batch[i];
                CacheEntryOptions stored = StoredOptions(options, options?.ExpectedScopeVersion ?? version);
                StoreResult result = await _store.TryStoreAsync(scope, question, response, vectors[i], stored, cancellationToken).ConfigureAwait(false);
                if (!result.IsStored)
                {
                    rejected.Add(new CacheSeedRejection(question, result.Status, result.Reason));
                }
            }
        }

        return new CacheSeedResult(entries.Count - rejected.Count, rejected);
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

        long version;
        string operation = SemdisConstants.Telemetry.Values.OperationVersion;
        try
        {
            // Read first, before any other work, so a late answer cannot resurrect invalidated data.
            version = await ScopeVersionAsync(options, cancellationToken).ConfigureAwait(false);
            operation = SemdisConstants.Telemetry.Values.Exact;
            CacheLookupResult exact = await _store.FindExactAsync(scope, question, cancellationToken).ConfigureAwait(false);
            if (exact.IsHit)
            {
                return exact.Entry.Response;
            }
        }
        catch (Exception ex) when (ex is not ArgumentException && IsFallback(ex, cancellationToken))
        {
            // An ArgumentException says that the question is wrong, such as only white space. Hidden, it would cost a factory call every time.
            // Not shared: without a known version, a caller could get an answer that was started before an invalidation.
            ReportFailure(operation, ex);
            return await factory(state, cancellationToken).ConfigureAwait(false);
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
    public ValueTask<int> RemoveBySourceAsync(string sourceId, CancellationToken cancellationToken = default) =>
        _store.RemoveByTagAsync(scope, SourceTag(sourceId), cancellationToken);

    /// <inheritdoc/>
    public ValueTask<int> InvalidateScopeAsync(CancellationToken cancellationToken = default) => _store.RemoveScopeAsync(scope, cancellationToken);

    // Its own method, so that the closure is allocated only for a miss that may be shared. A call that starts just after an identical one ended
    // normally finds that answer in its semantic lookup, so it needs no second exact one.
    private Task<CachedResponse> CreateSharedAsync<TState>(SharedCalls sharedCalls, string question, TState state, Func<TState, CancellationToken, ValueTask<CachedResponse>> factory, CacheEntryOptions? options, long version, CancellationToken cancellationToken) =>
        sharedCalls.JoinAsync(scope, question, version, call => CreateAsync(question, state, factory, options, version, call, call.Token), cancellationToken);

    // What is left after an exact miss: embed, look for a similar question, and only then call the factory and store its answer.
    private async Task<CachedResponse> CreateAsync<TState>(string question, TState state, Func<TState, CancellationToken, ValueTask<CachedResponse>> factory, CacheEntryOptions? options, long version, SharedCalls.Call? shared, CancellationToken cancellationToken)
    {
        ReadOnlyMemory<float> vector = default;
        bool cacheWorks = true;
        string operation = SemdisConstants.Telemetry.Values.OperationEmbedding;
        try
        {
            vector = await _embedder.EmbedAsync(question, cancellationToken).ConfigureAwait(false);
            operation = SemdisConstants.Telemetry.Values.Semantic;
            CacheLookupResult similar = await _store.FindSimilarAsync(scope, vector, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (similar.IsHit)
            {
                return similar.Entry.Response;
            }
        }
        catch (Exception ex) when (IsFallback(ex, cancellationToken))
        {
            ReportFailure(operation, ex);
            cacheWorks = false;
        }

        CachedResponse response = await factory(state, cancellationToken).ConfigureAwait(false);
        shared?.IsPaid = true;
        if (!cacheWorks)
        {
            return response; // not stored: after a failure this call leaves the cache alone, so it waits for at most one failing operation
        }

        // The answer is paid for: from here on it is always returned. Storing it ignores the caller's cancellation, and a store
        // failure only means the answer is not cached. Reuses the vector: a miss embeds exactly once.
        try
        {
            if (Kept(response) is { } kept)
            {
                await _store.TryStoreAsync(scope, question, kept, vector, StoredOptions(options, version), CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or InsufficientExecutionStackException))
        {
            ReportFailure(SemdisConstants.Telemetry.Values.OperationWrite, ex); // never thrown; see ISemdisScopedCache.GetOrCreateAsync
        }

        return response;
    }

    // Whether the factory can answer although the cache failed. A caller that cancelled wants no answer, and a fatal error must stay visible.
    private bool IsFallback(Exception error, CancellationToken cancellationToken) =>
        !owner.ThrowOnCacheFailure && !cancellationToken.IsCancellationRequested && error is not (OutOfMemoryException or InsufficientExecutionStackException);

    private void ReportFailure(string operation, Exception error)
    {
        try
        {
            SemdisCacheTelemetry.RecordFallback(owner.Name, operation, error);
            owner.OnCacheFailure?.Invoke(owner.Name, error);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or InsufficientExecutionStackException))
        {
            // Deliberately ignored: a failing handler or metric listener must not fail a request that the cache itself could not fail.
        }
    }

    // A removal that can find nothing must not look like one that found nothing.
    private string SourceTag(string sourceId) => owner.RemovesBySource
        ? new CachedSource(sourceId).RemovalTag
        : throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.RemovalBySourceOff, owner.Name));

    // Without the sources when the cache saves none; null when nothing is left to save, or the factory returned null.
    private CachedResponse? Kept(CachedResponse? response)
    {
        if (response is null || owner.KeepsSources || response.Sources.Count == 0)
        {
            return response;
        }

        return response.HasAnswer ? response.WithoutSources() : null;
    }

    private CachedResponse KeptOrThrow(CachedResponse response) =>
        Kept(response) ?? throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.SourcesNotSaved, owner.Name));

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
