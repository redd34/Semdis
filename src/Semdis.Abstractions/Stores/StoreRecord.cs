using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Scoping;

namespace Semdis.Abstractions.Stores;

/// <summary>
/// One entry as a provider of <see cref="SemdisStoreBase"/> keeps it. A provider holds at most one record for each pair of
/// <paramref name="Scope"/> and <paramref name="Key"/>, and returns every member as it was written.
/// </summary>
/// <param name="Scope">The <see cref="CacheScope.Fingerprint"/> of the entry's scope.</param>
/// <param name="Key">The exact-match key: a hex SHA-256 over the exact-match mode and the question's storage key.</param>
/// <param name="EntryId">The id of the entry. A later write of the same question has a new id.</param>
/// <param name="ScopeVersion">The scope version the writer read before it wrote.</param>
/// <param name="Question">The question as it was given.</param>
/// <param name="Response">The answer text.</param>
/// <param name="Tags">The tags, without duplicates. Empty when there are none.</param>
/// <param name="Embedding">The question's vector, of unit length. A provider returns it bit for bit.</param>
/// <param name="ExpiresAt">When the entry expires, in microseconds since 1970-01-01 UTC, or <see cref="NeverExpires"/>.</param>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public sealed record StoreRecord(
    string Scope,
    string Key,
    Guid EntryId,
    long ScopeVersion,
    string Question,
    string Response,
    IReadOnlyList<string> Tags,
    ReadOnlyMemory<float> Embedding,
    long ExpiresAt)
{
    /// <summary>
    /// Gets the sources of the answer as <see cref="Results.CachedResponse.SerializeSources"/> wrote them, or <see langword="null"/> when it has none.
    /// Keep the text unchanged. A record written before a provider kept sources has none.
    /// </summary>
    public string? Sources { get; init; }

    /// <summary>
    /// Gets the <see cref="CacheScope.FingerprintOfTenant"/> of the entry's tenant, or <see langword="null"/> when the provider does not keep it or the record is
    /// from before it did. Keep it when the provider says that it <c>KeepsTenants</c>.
    /// </summary>
    public string? Tenant { get; init; }

    /// <summary>
    /// Gets other facts about the entry, such as what its answer cost, as one short text of <see cref="SemdisStoreBase"/>, or <see langword="null"/> when there are none.
    /// Keep the text unchanged, like <see cref="Tenant"/>.
    /// </summary>
    public string? Details { get; init; }

    /// <summary>The <see cref="ExpiresAt"/> of an entry that never expires: 2^53 - 1, which JSON, Lua and a double all hold exactly.</summary>
    public const long NeverExpires = AbstractionsConstants.Limits.NeverExpires;
}
