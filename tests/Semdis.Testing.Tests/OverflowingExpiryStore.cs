using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: adds the time to live to the clock without a limit, so a huge one overflows.</summary>
public class OverflowingExpiryStore(ISemdisStore inner, TimeProvider time) : DelegatingStore(inner)
{
    public override ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (options?.TimeToLive is { } timeToLive && timeToLive > TimeSpan.Zero)
        {
            _ = time.GetUtcNow() + timeToLive;
        }

        return base.StoreAsync(scope, question, response, embedding, options, cancellationToken);
    }
}
