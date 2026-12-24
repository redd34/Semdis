using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: a rejected write removes the entry it would have replaced, as a store that writes, checks and then deletes.</summary>
public class DestroyingReplaceStore(ISemdisStore inner) : DelegatingStore(inner)
{
    public override async ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        StoreResult result = await base.TryStoreAsync(scope, question, response, embedding, options, cancellationToken);
        if (result.Status == StoreStatus.RejectedStaleScope && (await Inner.FindExactAsync(scope, question, cancellationToken)).Entry is { } old)
        {
            await Inner.RemoveAsync(scope, old.Id, cancellationToken);
        }

        return result;
    }
}
