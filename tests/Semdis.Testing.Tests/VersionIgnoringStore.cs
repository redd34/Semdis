using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: strips version tokens and reports a constant scope version, so late writes are always accepted.</summary>
public class VersionIgnoringStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private static CacheEntryOptions? WithoutVersion(CacheEntryOptions? options) => options is null
        ? null
        : new CacheEntryOptions { TimeToLive = options.TimeToLive, Tags = options.Tags };

    public override ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => base.StoreAsync(scope, question, response, embedding, WithoutVersion(options), cancellationToken);

    public override ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => base.TryStoreAsync(scope, question, response, embedding, WithoutVersion(options), cancellationToken);

    public override ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default) => new(0L);
}
