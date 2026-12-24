using System.Text;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>
/// Deliberately broken: keeps text as a C string of UTF-8 bytes, so it is cut at U+0000 and an unpaired surrogate becomes U+FFFD,
/// with no error.
/// </summary>
public class ByteTextStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private static string Stored(string text) => text is null ? null! : Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text)).Split('\0')[0];

    public override ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => base.StoreAsync(
            scope,
            Stored(question),
            response is null ? null! : new CachedResponse(Stored(response.Text), response.Sources),
            embedding,
            options?.Tags is null ? options : new CacheEntryOptions { Tags = [.. options.Tags.Select(Stored)], TimeToLive = options.TimeToLive },
            cancellationToken);

    public override ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default)
        => base.FindExactAsync(scope, Stored(question), cancellationToken);

    public override ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default)
        => base.RemoveByTagAsync(scope, Stored(tag), cancellationToken);
}
