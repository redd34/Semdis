using System.Diagnostics;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Constants;

namespace Semdis.Telemetry;

/// <summary>
/// An <see cref="ISemdisStore"/> that passes every call to another store and records what happened on the <c>Semdis</c> meter.
/// Results and exceptions are passed on unchanged. No question, answer, vector, tag or scope value is ever recorded.
/// </summary>
/// <remarks>
/// <c>AddMetrics()</c> creates one per cache. Without dependency injection, wrap your store by hand and pass the result to the
/// <see cref="SemdisCache"/> constructor.
/// </remarks>
public class MeteredStore : ISemdisStore
{
    private readonly string _cacheName;
    private volatile bool _statsUnavailable;

    /// <summary>Initializes a new instance of the <see cref="MeteredStore"/> class.</summary>
    /// <param name="inner">The store that does the work.</param>
    /// <param name="cacheName">The cache name, reported as <c>semdis.cache.name</c>.</param>
    /// <param name="capabilities">What <paramref name="inner"/> supports. Entry count, size and limits are reported only with <see cref="StoreCapabilities.SizeLimits"/>, because only those stores can say their size cheaply.</param>
    /// <param name="settings">The cache settings that hold the limits, or <see langword="null"/> to report no limits.</param>
    public MeteredStore(ISemdisStore inner, string cacheName, StoreCapabilities capabilities, StoreSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentException.ThrowIfNullOrEmpty(cacheName);
        Inner = inner;
        _cacheName = cacheName;
        MaxEntries = settings?.MaxEntries;
        MaxBytes = settings?.MaxBytes;
        if (capabilities.HasFlag(StoreCapabilities.SizeLimits))
        {
            SemdisCacheTelemetry.Track(this);
        }
    }

    /// <summary>Gets the store that does the work.</summary>
    public ISemdisStore Inner { get; }

    /// <inheritdoc/>
    public float SimilarityThreshold => Inner.SimilarityThreshold;

    internal string CacheName => _cacheName;

    internal long? MaxEntries { get; }

    internal long? MaxBytes { get; }

    /// <inheritdoc/>
    public ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default) => Inner.GetStatsAsync(cancellationToken);

    /// <inheritdoc/>
    public ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default) =>
        SemdisCacheTelemetry.LookupsObserved ? MeasureExactAsync(scope, question, cancellationToken) : Inner.FindExactAsync(scope, question, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default) =>
        SemdisCacheTelemetry.LookupsObserved ? MeasureSimilarAsync(scope, embedding, threshold, cancellationToken) : Inner.FindSimilarAsync(scope, embedding, threshold, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>Recorded as one semantic lookup, whatever the number of candidates. It is a hit when the best one reaches <see cref="SimilarityThreshold"/>.</remarks>
    public ValueTask<IReadOnlyList<CacheLookupResult>> FindCandidatesAsync(CacheScope scope, ReadOnlyMemory<float> embedding, int count, float? threshold = null, CancellationToken cancellationToken = default) =>
        SemdisCacheTelemetry.LookupsObserved ? MeasureCandidatesAsync(scope, embedding, count, threshold, cancellationToken) : Inner.FindCandidatesAsync(scope, embedding, count, threshold, cancellationToken);

    /// <inheritdoc/>
    public async ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        long start = Stopwatch.GetTimestamp();
        CacheEntry entry;
        try
        {
            entry = await Inner.StoreAsync(scope, question, response, embedding, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RecordFailedWrite(start, ex);
            throw;
        }

        // StoreAsync does not say whether it replaced an entry.
        SemdisCacheTelemetry.RecordWrite(_cacheName, SemdisConstants.Telemetry.Values.Stored, start);
        return entry;
    }

    /// <inheritdoc/>
    public async ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        long start = Stopwatch.GetTimestamp();
        StoreResult result;
        try
        {
            result = await Inner.TryStoreAsync(scope, question, response, embedding, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RecordFailedWrite(start, ex);
            throw;
        }

        SemdisCacheTelemetry.RecordWrite(_cacheName, WriteResult(result.Status), start, result is { Status: StoreStatus.RejectedTooLarge, Reason: { } reason } && SemdisConstants.Rejections.SizeCodes.Contains(reason) ? reason : null);
        return result;
    }

    /// <inheritdoc/>
    public async ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default)
    {
        try
        {
            return await Inner.GetScopeVersionAsync(scope, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RecordError(SemdisConstants.Telemetry.Values.OperationVersion, ex);
            throw;
        }
    }

    /// <inheritdoc/>
    public async ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default)
    {
        bool removed;
        try
        {
            removed = await Inner.RemoveAsync(scope, entryId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RecordError(SemdisConstants.Telemetry.Values.OperationRemove, ex);
            throw;
        }

        SemdisCacheTelemetry.RecordRemovals(_cacheName, SemdisConstants.Telemetry.Values.ReasonEntry, removed ? 1 : 0);
        return removed;
    }

    /// <inheritdoc/>
    public ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default) =>
        MeasureRemovalAsync(static (store, state, token) => store.RemoveScopeAsync(state, token), scope, SemdisConstants.Telemetry.Values.ReasonScope, SemdisConstants.Telemetry.Values.OperationRemove, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<int> RemoveTenantAsync(string tenantId, CancellationToken cancellationToken = default) =>
        MeasureRemovalAsync(static (store, state, token) => store.RemoveTenantAsync(state, token), tenantId, SemdisConstants.Telemetry.Values.ReasonTenant, SemdisConstants.Telemetry.Values.OperationRemove, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default) =>
        MeasureRemovalAsync(static (store, state, token) => store.RemoveByTagAsync(state.scope, state.tag, token), (scope, tag), SemdisConstants.Telemetry.Values.ReasonTag, SemdisConstants.Telemetry.Values.OperationRemove, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<int> CompactAsync(CancellationToken cancellationToken = default) =>
        MeasureRemovalAsync(static (store, _, token) => store.CompactAsync(token), 0, SemdisConstants.Telemetry.Values.ReasonExpired, SemdisConstants.Telemetry.Values.OperationCompact, cancellationToken);

    // Called from a gauge callback, which cannot wait. A store that does not answer at once is never asked again; one that fails is asked next time.
    internal bool TryReadStats(out StoreStats stats)
    {
        stats = default;
        if (_statsUnavailable)
        {
            return false;
        }

        CancellationTokenSource? cancellation = new();
        try
        {
            ValueTask<StoreStats> pending = Inner.GetStatsAsync(cancellation.Token);
            if (pending.IsCompletedSuccessfully)
            {
#pragma warning disable VSTHRD103 // The task already completed successfully (checked above), so Result does not block.
                stats = pending.Result;
#pragma warning restore VSTHRD103
                return true;
            }

            _statsUnavailable = !pending.IsCompleted;
            _ = CancelAsync(pending, cancellation);
            cancellation = null; // disposed there
            return false;
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or InsufficientExecutionStackException))
        {
            return false;
        }
        finally
        {
            cancellation?.Dispose();
        }
    }

    // Stops a query whose answer nobody needs, and awaits it so that a late failure is not reported as an unobserved exception.
    private static async Task CancelAsync(ValueTask<StoreStats> pending, CancellationTokenSource cancellation)
    {
        try
        {
            await Task.WhenAll(cancellation.CancelAsync(), pending.AsTask()).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or InsufficientExecutionStackException))
        {
            // Deliberately ignored: reading metrics must never disturb the application.
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    private static string WriteResult(StoreStatus status) => status switch
    {
        StoreStatus.Stored => SemdisConstants.Telemetry.Values.Stored,
        StoreStatus.Replaced => SemdisConstants.Telemetry.Values.Replaced,
        StoreStatus.RejectedTooLarge => SemdisConstants.Telemetry.Values.RejectedTooLarge,
        StoreStatus.RejectedStaleScope => SemdisConstants.Telemetry.Values.RejectedStaleScope,
        StoreStatus.RejectedByPolicy => SemdisConstants.Telemetry.Values.RejectedByPolicy,
        _ => SemdisConstants.Telemetry.Values.Error, // a store that returned default(StoreResult): nothing was stored and nobody said why
    };

    private async ValueTask<CacheLookupResult> MeasureExactAsync(CacheScope scope, string question, CancellationToken cancellationToken)
    {
        long start = Stopwatch.GetTimestamp();
        CacheLookupResult result;
        try
        {
            result = await Inner.FindExactAsync(scope, question, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RecordFailedLookup(SemdisConstants.Telemetry.Values.Exact, start, ex);
            throw;
        }

        SemdisCacheTelemetry.RecordLookup(_cacheName, SemdisConstants.Telemetry.Values.Exact, LookupResult(result), start);
        return result;
    }

    private async ValueTask<CacheLookupResult> MeasureSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold, CancellationToken cancellationToken)
    {
        long start = Stopwatch.GetTimestamp();
        CacheLookupResult result;
        try
        {
            result = await Inner.FindSimilarAsync(scope, embedding, threshold, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RecordFailedLookup(SemdisConstants.Telemetry.Values.Semantic, start, ex);
            throw;
        }

        SemdisCacheTelemetry.RecordLookup(_cacheName, SemdisConstants.Telemetry.Values.Semantic, LookupResult(result), start);
        return result;
    }

    private async ValueTask<IReadOnlyList<CacheLookupResult>> MeasureCandidatesAsync(CacheScope scope, ReadOnlyMemory<float> embedding, int count, float? threshold, CancellationToken cancellationToken)
    {
        long start = Stopwatch.GetTimestamp();
        IReadOnlyList<CacheLookupResult> found;
        try
        {
            found = await Inner.FindCandidatesAsync(scope, embedding, count, threshold, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RecordFailedLookup(SemdisConstants.Telemetry.Values.Semantic, start, ex);
            throw;
        }

        // A near miss is not an answer, so it must not raise the hit rate.
        CacheLookupResult best = found.Count > 0 && found[0].Similarity >= SimilarityThreshold ? found[0] : CacheLookupResult.Miss;
        SemdisCacheTelemetry.RecordLookup(_cacheName, SemdisConstants.Telemetry.Values.Semantic, LookupResult(best), start);
        return found;
    }

    private async ValueTask<int> MeasureRemovalAsync<TState>(Func<ISemdisStore, TState, CancellationToken, ValueTask<int>> remove, TState state, string reason, string operation, CancellationToken cancellationToken)
    {
        int removed;
        try
        {
            removed = await remove(Inner, state, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RecordError(operation, ex);
            throw;
        }

        SemdisCacheTelemetry.RecordRemovals(_cacheName, reason, removed);
        return removed;
    }

    private static string LookupResult(in CacheLookupResult result) => result.IsHit ? SemdisConstants.Telemetry.Values.Hit : SemdisConstants.Telemetry.Values.Miss;

    private void RecordFailedLookup(string stage, long start, Exception exception)
    {
        SemdisCacheTelemetry.RecordLookup(_cacheName, stage, exception is OperationCanceledException ? SemdisConstants.Telemetry.Values.Cancelled : SemdisConstants.Telemetry.Values.Error, start);
        RecordError(stage, exception); // the operation names of the two lookups are their stage names
    }

    private void RecordFailedWrite(long start, Exception exception)
    {
        if (exception is CacheEntryTooLargeException)
        {
            SemdisCacheTelemetry.RecordWrite(_cacheName, SemdisConstants.Telemetry.Values.RejectedTooLarge, start);
            return;
        }

        if (exception is CacheEntryRefusedException)
        {
            SemdisCacheTelemetry.RecordWrite(_cacheName, SemdisConstants.Telemetry.Values.RejectedByPolicy, start);
            return;
        }

        SemdisCacheTelemetry.RecordWrite(_cacheName, exception is OperationCanceledException ? SemdisConstants.Telemetry.Values.Cancelled : SemdisConstants.Telemetry.Values.Error, start);
        RecordError(SemdisConstants.Telemetry.Values.OperationWrite, exception);
    }

    // A cancelled call is not an error.
    private void RecordError(string operation, Exception exception)
    {
        if (exception is not OperationCanceledException)
        {
            SemdisCacheTelemetry.RecordError(_cacheName, operation, exception);
        }
    }
}
