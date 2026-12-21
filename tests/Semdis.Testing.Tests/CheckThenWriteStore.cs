using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>
/// Deliberately broken: checks the version token, then writes without it in a second step, as a store that reads the version and
/// inserts outside one transaction. So that it loses the race every time and not by chance, it waits between the two steps for an
/// invalidation of this store (at most one second, so tests that never invalidate still finish).
/// </summary>
public class CheckThenWriteStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private static readonly TimeSpan s_maxPause = TimeSpan.FromSeconds(1);

    private TaskCompletionSource _invalidated = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override async ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (options?.ExpectedScopeVersion is not { } expected)
        {
            return await base.TryStoreAsync(scope, question, response, embedding, options, cancellationToken);
        }

        if (expected != await Inner.GetScopeVersionAsync(scope, cancellationToken))
        {
            return StoreResult.RejectedStaleScope();
        }

        Task invalidated = Volatile.Read(ref _invalidated).Task;
        await Task.WhenAny(invalidated, Task.Delay(s_maxPause, cancellationToken));
        return await base.TryStoreAsync(scope, question, response, embedding, new CacheEntryOptions { Tags = options.Tags, TimeToLive = options.TimeToLive }, cancellationToken);
    }

    public override async ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default)
    {
        int removed = await base.RemoveScopeAsync(scope, cancellationToken);
        Interlocked.Exchange(ref _invalidated, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
        return removed;
    }
}
