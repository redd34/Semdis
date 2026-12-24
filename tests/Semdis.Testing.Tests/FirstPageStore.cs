using System.Collections.Concurrent;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>
/// Deliberately broken: a removal deletes only the first page of its matches, as a store that does not follow a continuation, and still
/// reports them all, so only what stays readable gives it away.
/// </summary>
public class FirstPageStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private const int PageSize = 100;

    private readonly ConcurrentQueue<Guid> _stored = [];

    public override async ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        CacheEntry entry = await base.StoreAsync(scope, question, response, embedding, options, cancellationToken);
        _stored.Enqueue(entry.Id);
        return entry;
    }

    public override async ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default)
        => await RemoveFirstPageAsync(scope, cancellationToken) ?? await base.RemoveScopeAsync(scope, cancellationToken);

    public override async ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default)
        => await RemoveFirstPageAsync(scope, cancellationToken) ?? await base.RemoveByTagAsync(scope, tag, cancellationToken);

    // Null when one page holds everything. The kit's large removals fill one scope, with one tag or none.
    private async Task<int?> RemoveFirstPageAsync(CacheScope scope, CancellationToken cancellationToken)
    {
        int matches = _stored.Count;
        if (matches <= PageSize)
        {
            return null;
        }

        for (int i = 0; i < PageSize && _stored.TryDequeue(out Guid id); i++)
        {
            await Inner.RemoveAsync(scope, id, cancellationToken);
        }

        return matches;
    }
}
