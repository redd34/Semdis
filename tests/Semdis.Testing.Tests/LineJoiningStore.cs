using System.Text.RegularExpressions;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: joins the lines of every question, so a program matches one with other line breaks or indentation.</summary>
public class LineJoiningStore(ISemdisStore inner) : DelegatingStore(inner)
{
    public override ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => base.StoreAsync(scope, Join(question), response, embedding, options, cancellationToken);

    public override ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => base.TryStoreAsync(scope, Join(question), response, embedding, options, cancellationToken);

    public override ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default)
        => base.FindExactAsync(scope, Join(question), cancellationToken);

    // A null or empty question still reaches the inner store, so only the matching rule changes.
    private static string Join(string question) => string.IsNullOrEmpty(question) ? question : Regex.Replace(question, @"\s*\n\s*", " ", RegexOptions.None, TimeSpan.FromSeconds(1));
}
