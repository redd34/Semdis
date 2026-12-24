using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: keeps the answer without its sources, while claiming to support them.</summary>
public class SourceDroppingStore(ISemdisStore inner) : DelegatingStore(inner)
{
    public override ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => base.StoreAsync(scope, question, response is null ? null! : new CachedResponse(response.Text), embedding, options, cancellationToken);
}
