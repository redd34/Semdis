using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Sizing;

/// <summary>
/// Estimates the memory an entry costs, including its share of the cache's indexes. This is the
/// single source of truth for <see cref="CacheEntry.EstimatedBytes"/>; tests pin its values.
/// </summary>
/// <remarks>
/// Assumes a 64-bit runtime. Not counted: the shared <see cref="CacheScope"/>, per-scope partition
/// objects, and queue slots of removed entries waiting to be cleaned up.
/// </remarks>
public class DefaultSizeEstimator : ISizeEstimator
{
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
        long bytes = InMemoryConstants.SizeEstimator.FixedOverhead
            + StringBytes(question.Length)
            + (ReferenceEquals(canonicalKey, question) ? 0 : StringBytes(canonicalKey.Length))
            + StringBytes(response.Length)
            + FloatArrayBytes(dimensions);

        if (tags.Length > 0)
        {
            bytes += InMemoryConstants.SizeEstimator.TagArrayBytes;
            foreach (string tag in tags)
            {
                bytes += StringBytes(tag.Length) + InMemoryConstants.SizeEstimator.TagSlotBytes;
            }
        }

        if (hasExpiry)
        {
            bytes += InMemoryConstants.SizeEstimator.ExpiryNodeBytes;
        }

        return bytes;
    }

    /// <summary>8 header + 8 method table + 4 length + 2 per char + 2 terminator, rounded up to 8.</summary>
    internal static long StringBytes(int length) => Align8(InMemoryConstants.SizeEstimator.StringHeaderBytes + (InMemoryConstants.SizeEstimator.CharBytes * length));

    /// <summary>16 header + 8 length and padding + 4 per float, rounded up to 8.</summary>
    internal static long FloatArrayBytes(int dimensions) => Align8(InMemoryConstants.SizeEstimator.ArrayHeaderBytes + (InMemoryConstants.SizeEstimator.FloatBytes * dimensions));

    private static long Align8(long value) => (value + InMemoryConstants.SizeEstimator.AlignmentMask) & ~InMemoryConstants.SizeEstimator.AlignmentMask;
}
