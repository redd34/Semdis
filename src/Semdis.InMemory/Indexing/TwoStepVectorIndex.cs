using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using Semdis.Abstractions.Indexing;
using Semdis.Abstractions.Interfaces;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Indexing;

/// <summary>
/// An exact index over the vectors of one partition that rules most of them out from a compressed copy. It returns the same slot and
/// the same score as <see cref="FlatVectorIndex{TScorer}"/> over <see cref="CosineUnitScorer"/>.
/// </summary>
/// <remarks>
/// <para>
/// Each vector is also kept as one signed byte per dimension, split into a slice (about a third) and the rest. A lookup computes the
/// <em>most</em> a vector could score, first from the slice, then from both parts, and skips it when that is below the threshold or the
/// best score so far. Only the survivors get the full comparison, so compression decides what to skip and never what to return.
/// </para>
/// <para>
/// A scope below the minimum size keeps no compressed copies and is scanned directly. Once it has them, it drops them below half that size.
/// </para>
/// </remarks>
public class TwoStepVectorIndex : IVectorIndex
{
    private readonly TwoStepLayout _layout;
    private readonly int _minEntries;
    private float[][] _vectors = [];
    private CompressedVectors? _compressed;
    private int _count;

    /// <summary>Initializes a new instance of the <see cref="TwoStepVectorIndex"/> class.</summary>
    /// <param name="layout">How vectors are split.</param>
    /// <param name="minEntries">The size at which compressed copies start.</param>
    internal TwoStepVectorIndex(TwoStepLayout layout, int minEntries)
    {
        _layout = layout;
        _minEntries = minEntries;
    }

    /// <inheritdoc/>
    public int Dimensions => _layout.Dimensions;

    /// <inheritdoc/>
    public int Count => _count;

    /// <summary>Gets the number of compressed blocks held; 0 while the scope is scanned directly.</summary>
    internal int CompressedBlockCount => _compressed?.BlockCount ?? 0;

    /// <summary>Gets the number of compressed blocks there is room for without growing the list.</summary>
    internal int CompressedBlockCapacity => _compressed?.BlockCapacity ?? 0;

    /// <inheritdoc/>
    public int Add(float[] unitVector)
    {
        ThrowIfWrongLength(unitVector, nameof(unitVector));

        // Everything that allocates comes first, so running out of memory leaves the index as it was.
        int slot = _count;
        if (slot == _vectors.Length)
        {
            Array.Resize(ref _vectors, Math.Max(InMemoryConstants.FlatIndex.InitialCapacity, slot * 2));
        }

        CompressedVectors? compressed = _compressed;
        if (compressed is null && slot + 1 >= _minEntries)
        {
            compressed = CompressAll();
        }

        compressed?.Write(slot, unitVector);
        _compressed = compressed;
        _vectors[slot] = unitVector;
        _count = slot + 1;
        return slot;
    }

    /// <inheritdoc/>
    public void Replace(int slot, float[] unitVector)
    {
        ThrowIfNoSuchSlot(slot);
        ThrowIfWrongLength(unitVector, nameof(unitVector));
        _compressed?.Write(slot, unitVector);
        _vectors[slot] = unitVector;
    }

    /// <inheritdoc/>
    public int RemoveAt(int slot)
    {
        ThrowIfNoSuchSlot(slot);
        int last = _count - 1;
        int moved = -1;
        if (slot != last)
        {
            _vectors[slot] = _vectors[last];
            _compressed?.Copy(last, slot);
            moved = last;
        }

        _vectors[last] = null!;
        _count = last;
        if (2L * last < _minEntries)
        {
            _compressed = null;
        }

        _compressed?.Trim(last);
        return moved;
    }

    /// <inheritdoc/>
    public void Clear()
    {
        _vectors = [];
        _compressed = null;
        _count = 0;
    }

    /// <inheritdoc/>
    public bool TryFindBest(ReadOnlySpan<float> query, float queryNorm, float minScore, ReadOnlySpan<long> expiresAtTimestamps, long now, out VectorMatch best)
    {
        ThrowIfWrongLength(query, nameof(query));

        // The store never sends a query whose squared length is not a normal number, but another caller could, and its values cannot be scaled safely.
        Candidate candidate = _compressed is { } compressed && float.IsNormal(queryNorm * queryNorm)
            ? FindCompressed(compressed, query, queryNorm, minScore, expiresAtTimestamps, now)
            : FindDirect(query, expiresAtTimestamps, now);
        if (candidate.Slot >= 0)
        {
            float similarity = CosineUnitScorer.Finish(candidate.Raw, queryNorm);
            if (similarity >= minScore)
            {
                best = new VectorMatch(candidate.Slot, similarity);
                return true;
            }
        }

        best = default;
        return false;
    }

    /// <summary>The flat scan: the full comparison with every vector.</summary>
    private Candidate FindDirect(ReadOnlySpan<float> query, ReadOnlySpan<long> expiresAtTimestamps, long now)
    {
        var best = new Candidate(-1, float.NegativeInfinity);
        for (int slot = 0; slot < _count; slot++)
        {
            best = Better(best, slot, query, expiresAtTimestamps, now);
        }

        return best;
    }

    private Candidate FindCompressed(CompressedVectors compressed, ReadOnlySpan<float> query, float queryNorm, float minScore, ReadOnlySpan<long> expiresAtTimestamps, long now)
    {
        sbyte[]? rented = _layout.CodeLength > InMemoryConstants.TwoStepIndex.StackCodeLength ? ArrayPool<sbyte>.Shared.Rent(_layout.CodeLength) : null;
        try
        {
            var compressedQuery = new CompressedQuery(_layout, query, queryNorm, rented is null ? stackalloc sbyte[InMemoryConstants.TwoStepIndex.StackCodeLength] : rented);
            return compressedQuery.HasUnitLength
                ? FindInBlocks(compressed, compressedQuery, query, queryNorm, minScore, expiresAtTimestamps, now)
                : FindDirect(query, expiresAtTimestamps, now);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<sbyte>.Shared.Return(rented);
            }
        }
    }

    private Candidate FindInBlocks(CompressedVectors compressed, in CompressedQuery compressedQuery, ReadOnlySpan<float> query, float queryNorm, float minScore, ReadOnlySpan<long> expiresAtTimestamps, long now)
    {
        Span<float> sliceMaximums = stackalloc float[_layout.RowsPerBlock];

        // The scorer reports scores this close to 1 as 1, and any score below -1 as -1, so those satisfy a threshold their raw score misses.
        float limit = minScore <= -1f
            ? float.NegativeInfinity
            : MathF.Min(minScore, 1f - InMemoryConstants.Scoring.NearIdenticalTolerance) - _layout.Margin;
        var best = new Candidate(-1, float.NegativeInfinity);
        for (int first = 0; first < _count; first += _layout.RowsPerBlock)
        {
            CompressedVectors.Block block = compressed.GetBlock(first / _layout.RowsPerBlock);
            ulong possible = block.FindPossible(compressedQuery, limit, sliceMaximums);
            for (; possible != 0; possible &= possible - 1)
            {
                int row = BitOperations.TrailingZeroCount(possible);
                int slot = first + row;
                if (slot >= _count)
                {
                    break; // the unused end of the last block
                }

                if (sliceMaximums[row] + block.RestMaximum(compressedQuery, row) < limit)
                {
                    continue;
                }

                Candidate next = Better(best, slot, query, expiresAtTimestamps, now);
                if (next.Slot != best.Slot)
                {
                    best = next;

                    // Never above 1, so a stored vector that is not unit length, whose maximum is unbounded, always gets its full comparison.
                    limit = MathF.Max(limit, MathF.Min(best.Raw / queryNorm, 1f) - _layout.Margin);
                }
            }
        }

        return best;
    }

    /// <summary>
    /// The full comparison, identical to the flat index: strictly better, so ties keep the first slot, and expiry is checked before
    /// the slot counts, so an expired entry never hides a live one.
    /// </summary>
    private Candidate Better(Candidate best, int slot, ReadOnlySpan<float> query, ReadOnlySpan<long> expiresAtTimestamps, long now)
    {
        float raw = CosineUnitScorer.Score(query, _vectors[slot]);
        return raw > best.Raw && now < expiresAtTimestamps[slot] ? new Candidate(slot, raw) : best;
    }

    /// <summary>Stops a vector of another length before anything changes; half of it could already be compressed when the rest fails.</summary>
    private void ThrowIfWrongLength(ReadOnlySpan<float> vector, string paramName)
    {
        if (vector.Length != Dimensions)
        {
            throw new ArgumentException(InMemoryConstants.Messages.TwoStepVectorLength, paramName);
        }
    }

    private void ThrowIfNoSuchSlot(int slot)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, _count);
    }

    private CompressedVectors CompressAll()
    {
        var compressed = new CompressedVectors(_layout);
        for (int slot = 0; slot < _count; slot++)
        {
            compressed.Write(slot, _vectors[slot]);
        }

        return compressed;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Candidate(int Slot, float Raw);
}
