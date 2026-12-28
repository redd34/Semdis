using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Indexing;

namespace Semdis.Abstractions.Interfaces;

/// <summary>
/// Holds the unit-length vectors of one scope partition in slot order and finds the nearest one.
/// Slots are dense: slot <c>i</c> always matches entry <c>i</c> of the partition.
/// </summary>
/// <remarks>
/// Not thread-safe. The partition lock guards it: read lock for <see cref="TryFindBest"/> and <see cref="FindBest"/>, write lock for the rest.
/// Every member runs under that lock, so it must not call back into the store, and any lock it takes must be a leaf lock.
/// Mutators (<see cref="Add"/>, <see cref="Replace"/>, <see cref="RemoveAt"/>, <see cref="Clear"/>) must not throw; the
/// store calls them before changing its own state, so a throw leaves the store consistent but the index is then the
/// implementation's responsibility. The store does not trust what a search returns: a slot out of range, an
/// expired entry or a score below the threshold (or NaN) is treated as a miss.
/// </remarks>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public interface IVectorIndex
{
    /// <summary>Gets the vector length.</summary>
    int Dimensions { get; }

    /// <summary>Gets the number of vectors held.</summary>
    int Count { get; }

    /// <summary>Appends a vector. The array is immutable and may be kept without copying.</summary>
    /// <param name="unitVector">A unit-length vector with <see cref="Dimensions"/> components.</param>
    /// <returns>The new slot, equal to <see cref="Count"/> minus one.</returns>
    int Add(float[] unitVector);

    /// <summary>Replaces the vector in <paramref name="slot"/>.</summary>
    /// <param name="slot">An existing slot.</param>
    /// <param name="unitVector">A unit-length vector.</param>
    void Replace(int slot, float[] unitVector);

    /// <summary>Removes <paramref name="slot"/> by moving the last vector into it.</summary>
    /// <param name="slot">An existing slot.</param>
    /// <returns>The slot the moved vector came from (the old last slot), or <c>-1</c> if <paramref name="slot"/> was last.</returns>
    int RemoveAt(int slot);

    /// <summary>Removes every vector.</summary>
    void Clear();

    /// <summary>Finds the highest-scoring slot that has not expired.</summary>
    /// <param name="query">The query, not necessarily unit length.</param>
    /// <param name="queryNorm">The Euclidean norm of <paramref name="query"/>.</param>
    /// <param name="minScore">The inclusive minimum similarity; a best slot below it counts as not found.</param>
    /// <param name="expiresAtTimestamps">Per-slot expiry timestamps; <see cref="long.MaxValue"/> means never. A slot is expired when <paramref name="now"/> is at or past it.</param>
    /// <param name="now">The current timestamp.</param>
    /// <param name="best">The best live slot and its cosine similarity (rounding-snapped to 1 near 1).</param>
    /// <returns><see langword="true"/> when a live slot reaches <paramref name="minScore"/>.</returns>
    bool TryFindBest(ReadOnlySpan<float> query, float queryNorm, float minScore, ReadOnlySpan<long> expiresAtTimestamps, long now, out VectorMatch best);

    /// <summary>Finds the highest-scoring slots that have not expired, best first.</summary>
    /// <remarks>
    /// The default implementation calls <see cref="TryFindBest"/> once for each slot it finds, and once more when there are too few. An index that
    /// can find several in one pass should do that instead.
    /// </remarks>
    /// <param name="query">The query, not necessarily unit length.</param>
    /// <param name="queryNorm">The Euclidean norm of <paramref name="query"/>.</param>
    /// <param name="minScore">The inclusive minimum similarity.</param>
    /// <param name="expiresAtTimestamps">Per-slot expiry timestamps, as in <see cref="TryFindBest"/>.</param>
    /// <param name="now">The current timestamp.</param>
    /// <param name="best">Receives the slots and their similarities, each slot once. Its length is the most to find.</param>
    /// <returns>How many were found.</returns>
    int FindBest(ReadOnlySpan<float> query, float queryNorm, float minScore, ReadOnlySpan<long> expiresAtTimestamps, long now, Span<VectorMatch> best)
    {
        if (best.IsEmpty || !TryFindBest(query, queryNorm, minScore, expiresAtTimestamps, now, out VectorMatch match))
        {
            return 0;
        }

        if (best.Length == 1)
        {
            best[0] = match;
            return 1;
        }

        // A slot that is already found is marked as expired in a copy, so the next search returns the next best one.
        long[] rented = ArrayPool<long>.Shared.Rent(expiresAtTimestamps.Length);
        try
        {
            Span<long> expiry = rented.AsSpan(0, expiresAtTimestamps.Length);
            expiresAtTimestamps.CopyTo(expiry);
            int found = 0;
            do
            {
                best[found++] = match;
                if (found == best.Length || (uint)match.Slot >= (uint)expiry.Length)
                {
                    break;
                }

                expiry[match.Slot] = now;
            }
            while (TryFindBest(query, queryNorm, minScore, expiry, now, out match));

            return found;
        }
        finally
        {
            ArrayPool<long>.Shared.Return(rented);
        }
    }
}
