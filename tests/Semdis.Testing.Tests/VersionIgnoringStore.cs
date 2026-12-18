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

    public override CacheEntry Store(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
        => base.Store(scope, question, response, embedding, WithoutVersion(options));

    public override StoreResult TryStore(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
        => base.TryStore(scope, question, response, embedding, WithoutVersion(options));

    public override long GetScopeVersion(CacheScope scope) => 0;
}
