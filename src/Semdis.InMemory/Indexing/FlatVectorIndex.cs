using Semdis.Abstractions.Indexing;
using Semdis.Abstractions.Interfaces;
using Semdis.InMemory.Constants;
using Semdis.InMemory.Interfaces;

namespace Semdis.InMemory.Indexing;

/// <summary>
/// An exhaustive scan over the vectors of one partition. The scorer is a struct type argument, so
/// scoring is devirtualized and inlined; the loop makes no allocations and no interface calls.
/// </summary>
/// <typeparam name="TScorer">The similarity function.</typeparam>
public class FlatVectorIndex<TScorer> : IVectorIndex
    where TScorer : struct, ISimilarityScorer
{
    private float[][] _vectors = new float[InMemoryConstants.FlatIndex.InitialCapacity][];
    private int _count;

    /// <summary>Initializes a new instance of the <see cref="FlatVectorIndex{TScorer}"/> class.</summary>
    /// <param name="dimensions">The vector length.</param>
    public FlatVectorIndex(int dimensions) => Dimensions = dimensions;

    /// <inheritdoc/>
    public int Dimensions { get; }

    /// <inheritdoc/>
    public int Count => _count;

    /// <summary>Gets the vector in a slot, for an index that keeps more next to it.</summary>
    /// <param name="slot">An existing slot.</param>
    /// <returns>The vector.</returns>
    internal float[] GetVector(int slot) => _vectors[slot];

    /// <inheritdoc/>
    public int Add(float[] unitVector)
    {
        if (_count == _vectors.Length)
        {
            Array.Resize(ref _vectors, _count * 2);
        }

        _vectors[_count] = unitVector;
        return _count++;
    }

    /// <inheritdoc/>
    public void Replace(int slot, float[] unitVector) => _vectors[slot] = unitVector;

    /// <inheritdoc/>
    public int RemoveAt(int slot)
    {
        int last = _count - 1;
        int moved = -1;
        if (slot != last)
        {
            _vectors[slot] = _vectors[last];
            moved = last;
        }

        _vectors[last] = null!;
        _count = last;
        return moved;
    }

    /// <inheritdoc/>
    public void Clear()
    {
        Array.Clear(_vectors, 0, _count);
        _count = 0;
    }

    /// <inheritdoc/>
    public bool TryFindBest(ReadOnlySpan<float> query, float queryNorm, float minScore, ReadOnlySpan<long> expiresAtTimestamps, long now, out VectorMatch best)
    {
        // Ranking by the raw dot product avoids normalizing the query. Expiry is checked only for
        // slots that would become the best candidate.
        float[][] vectors = _vectors;
        int bestSlot = -1;
        float bestRaw = float.NegativeInfinity;
        for (int i = 0; i < _count; i++)
        {
            float raw = TScorer.Score(query, vectors[i]);
            if (raw > bestRaw && now < expiresAtTimestamps[i])
            {
                bestRaw = raw;
                bestSlot = i;
            }
        }

        if (bestSlot >= 0)
        {
            float similarity = TScorer.Finish(bestRaw, queryNorm);
            if (similarity >= minScore)
            {
                best = new VectorMatch(bestSlot, similarity);
                return true;
            }
        }

        best = default;
        return false;
    }

    /// <inheritdoc/>
    public int FindBest(ReadOnlySpan<float> query, float queryNorm, float minScore, ReadOnlySpan<long> expiresAtTimestamps, long now, Span<VectorMatch> best)
    {
        if (best.IsEmpty)
        {
            return 0;
        }

        // One pass that keeps the best slots so far in order, by the raw dot product as in TryFindBest.
        float[][] vectors = _vectors;
        int found = 0;
        for (int slot = 0; slot < _count; slot++)
        {
            float raw = TScorer.Score(query, vectors[slot]);
            bool full = found == best.Length;

            // Strictly better, so equal scores keep the first slot, and a NaN never gets in.
            if (raw > (full ? best[^1].Score : float.NegativeInfinity) && now < expiresAtTimestamps[slot])
            {
                int at = full ? found - 1 : found++;
                for (; at > 0 && raw > best[at - 1].Score; at--)
                {
                    best[at] = best[at - 1];
                }

                best[at] = new VectorMatch(slot, raw);
            }
        }

        for (int i = 0; i < found; i++)
        {
            float similarity = TScorer.Finish(best[i].Score, queryNorm);
            if (!(similarity >= minScore))
            {
                return i;
            }

            best[i] = new VectorMatch(best[i].Slot, similarity);
        }

        return found;
    }
}
