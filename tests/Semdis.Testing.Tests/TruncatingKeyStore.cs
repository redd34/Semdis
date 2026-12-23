using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: keys a question by its start only, as a store with a short key column that cuts longer text.</summary>
public class TruncatingKeyStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private const int KeyLength = 255;

    private static string Cut(string question) => question is { Length: > KeyLength } ? question[..KeyLength] : question;

    public override ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => base.StoreAsync(scope, Cut(question), response, embedding, options, cancellationToken);

    public override ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default)
        => base.FindExactAsync(scope, Cut(question), cancellationToken);
}
