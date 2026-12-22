using System.Collections.Concurrent;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>
/// Deliberately broken: a replaced entry keeps the tags, or the time to live, of the first write, as an upsert that leaves a column out.
/// </summary>
public class StaleOptionsStore(ISemdisStore inner, bool keepTags = false, bool keepTimeToLive = false) : DelegatingStore(inner)
{
    private readonly ConcurrentDictionary<(CacheScope Scope, string Question), CacheEntryOptions> _first = new();

    public override async ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        CacheEntry entry = await base.StoreAsync(scope, question, response, embedding, Stale(scope, question, options), cancellationToken);
        _first.TryAdd((scope, question), options ?? new CacheEntryOptions());
        return entry;
    }

    private CacheEntryOptions? Stale(CacheScope scope, string question, CacheEntryOptions? options)
    {
        if (scope is null || question is null || !_first.TryGetValue((scope, question), out CacheEntryOptions? first))
        {
            return options;
        }

        return new CacheEntryOptions
        {
            Tags = keepTags ? first.Tags : options?.Tags,
            TimeToLive = keepTimeToLive ? first.TimeToLive : options?.TimeToLive,
            ExpectedScopeVersion = options?.ExpectedScopeVersion,
        };
    }
}
