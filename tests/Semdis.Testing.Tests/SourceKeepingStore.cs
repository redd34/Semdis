using System.Collections.Concurrent;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: an answer without sources that replaces another one gets the sources of the old one, as an upsert that leaves out an empty column.</summary>
public class SourceKeepingStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private readonly ConcurrentDictionary<(CacheScope, string), IReadOnlyList<CachedSource>> _sources = new();

    public override ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (response?.Sources.Count > 0)
        {
            _sources[(scope, question)] = response.Sources;
        }
        else if (response is not null && _sources.TryGetValue((scope, question), out IReadOnlyList<CachedSource>? old))
        {
            response = new CachedResponse(response.Text, old);
        }

        return base.StoreAsync(scope, question, response!, embedding, options, cancellationToken);
    }
}
