using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: reports every successful write as <see cref="StoreStatus.Replaced"/>, as an upsert that cannot tell an insert from an update.</summary>
public class StatusMislabellingStore(ISemdisStore inner) : DelegatingStore(inner)
{
    public override async ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        StoreResult result = await base.TryStoreAsync(scope, question, response, embedding, options, cancellationToken);
        return result.IsStored ? StoreResult.Replaced(result.Entry) : result;
    }
}
