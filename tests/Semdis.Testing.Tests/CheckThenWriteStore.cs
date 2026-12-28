using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>
/// Deliberately broken: checks the version token, then writes without it in a second step, as a store that reads the version and
/// inserts outside one transaction. So that it loses the race every time and not by chance, it waits between the two steps for an
/// invalidation of this store (at most one second, so tests that never invalidate still finish). <paramref name="only"/> limits the
/// broken path to some writes, such as tagged ones or replaces; the others stay atomic.
/// </summary>
public class CheckThenWriteStore(ISemdisStore inner, Func<ISemdisStore, CacheScope, string, CacheEntryOptions, ValueTask<bool>>? only = null) : DelegatingStore(inner)
{
    private static readonly TimeSpan s_maxPause = TimeSpan.FromSeconds(1);

    private TaskCompletionSource _invalidated = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override async ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (options?.ExpectedScopeVersion is not { } expected || (only is not null && !await only(Inner, scope, question, options)))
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
        => Release(await base.RemoveScopeAsync(scope, cancellationToken));

    public override async ValueTask<int> RemoveTenantAsync(string tenantId, CancellationToken cancellationToken = default)
        => Release(await base.RemoveTenantAsync(tenantId, cancellationToken));

    public override async ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default)
        => Release(await base.RemoveByTagAsync(scope, tag, cancellationToken));

    public override async ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default)
        => Release(await base.RemoveAsync(scope, entryId, cancellationToken));

    private T Release<T>(T result)
    {
        Interlocked.Exchange(ref _invalidated, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
        return result;
    }
}
