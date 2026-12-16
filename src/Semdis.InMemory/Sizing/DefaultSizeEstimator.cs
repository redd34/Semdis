namespace Semdis.InMemory;

/// <summary>
/// Estimates the memory an entry costs, including its share of the cache's indexes. This is the
/// single source of truth for <see cref="CacheEntry.EstimatedBytes"/>; tests pin its values.
/// </summary>
/// <remarks>
/// Assumes a 64-bit runtime. Not counted: the shared <see cref="CacheScope"/>, per-scope partition
/// objects, and queue slots of removed entries waiting to be cleaned up.
/// </remarks>
public sealed class DefaultSizeEstimator : ISizeEstimator
{
    /// <summary>
    /// Fixed per-entry cost: entry object 96, response object 24, partition dictionary entry 40,
    /// dense list slot 8, id index node 48, eviction queue slot 8, rounding 8.
    /// </summary>
    internal const long FixedOverhead = 232;

    /// <summary>The expiry heap node of an entry with a time to live.</summary>
    internal const long ExpiryNodeBytes = 24;

    /// <summary>The tag array header (24) plus the read-only wrapper callers see (24).</summary>
    internal const long TagArrayBytes = 48;

    /// <summary>Each tag's array slot.</summary>
    internal const long TagSlotBytes = 8;

    /// <inheritdoc/>
    public long Estimate(string question, string canonicalKey, string response, int dimensions, string[] tags, bool hasExpiry) =>
        EstimateEntryBytes(question, canonicalKey, response, dimensions, tags, hasExpiry);

    /// <summary>Estimates the cost of one entry.</summary>
    /// <param name="question">The question as stored.</param>
    /// <param name="canonicalKey">The exact-match key.</param>
    /// <param name="response">The response text.</param>
    /// <param name="dimensions">The embedding length.</param>
    /// <param name="tags">The entry's tags.</param>
    /// <param name="hasExpiry">Whether the entry expires.</param>
    /// <returns>The estimated bytes.</returns>
    public static long EstimateEntryBytes(string question, string canonicalKey, string response, int dimensions, string[] tags, bool hasExpiry)
    {
        long bytes = FixedOverhead
            + StringBytes(question.Length)
            + (ReferenceEquals(canonicalKey, question) ? 0 : StringBytes(canonicalKey.Length))
            + StringBytes(response.Length)
            + FloatArrayBytes(dimensions);

        if (tags.Length > 0)
        {
            bytes += TagArrayBytes;
            foreach (string tag in tags)
            {
                bytes += StringBytes(tag.Length) + TagSlotBytes;
            }
        }

        if (hasExpiry)
        {
            bytes += ExpiryNodeBytes;
        }

        return bytes;
    }

    /// <summary>8 header + 8 method table + 4 length + 2 per char + 2 terminator, rounded up to 8.</summary>
    internal static long StringBytes(int length) => Align8(22L + (2L * length));

    /// <summary>16 header + 8 length and padding + 4 per float, rounded up to 8.</summary>
    internal static long FloatArrayBytes(int dimensions) => Align8(24L + (4L * dimensions));

    private static long Align8(long value) => (value + 7) & ~7L;
}
