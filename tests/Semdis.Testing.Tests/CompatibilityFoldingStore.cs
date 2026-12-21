using System.Text;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: folds every question with NFKC instead of the shared NFC normalizer, so full-width letters and the long s match plain ones.</summary>
public class CompatibilityFoldingStore(ISemdisStore inner) : DelegatingStore(inner)
{
    public override ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => base.StoreAsync(scope, Fold(question), response, embedding, options, cancellationToken);

    public override ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => base.TryStoreAsync(scope, Fold(question), response, embedding, options, cancellationToken);

    public override ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default)
        => base.FindExactAsync(scope, Fold(question), cancellationToken);

    // A null or empty question still reaches the inner store, so only the matching rule changes.
    private static string Fold(string question) => string.IsNullOrEmpty(question) ? question : question.Normalize(NormalizationForm.FormKC);
}
