using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: drops the tags of every entry and removes nothing by tag, while claiming to support tags.</summary>
public class TagIgnoringStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private static CacheEntryOptions? WithoutTags(CacheEntryOptions? options) => options is null
        ? null
        : new CacheEntryOptions { TimeToLive = options.TimeToLive, ExpectedScopeVersion = options.ExpectedScopeVersion };

    public override CacheEntry Store(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
        => base.Store(scope, question, response, embedding, WithoutTags(options));

    public override StoreResult TryStore(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
        => base.TryStore(scope, question, response, embedding, WithoutTags(options));

    public override int RemoveByTag(CacheScope scope, string tag) => 0;
}
