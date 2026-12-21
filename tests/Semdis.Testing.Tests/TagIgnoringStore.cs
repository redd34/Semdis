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

    public override ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => base.StoreAsync(scope, question, response, embedding, WithoutTags(options), cancellationToken);

    public override ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => base.TryStoreAsync(scope, question, response, embedding, WithoutTags(options), cancellationToken);

    public override ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default) => new(0);
}
