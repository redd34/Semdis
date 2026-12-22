using Semdis.Abstractions.Indexing;
using Semdis.Abstractions.Interfaces;

namespace Spike;

public enum Bug { None, RemoveAtForgetsToMoveLast, ReplaceIgnored, IgnoresQueryNorm, IgnoresExpiry }

/// <summary>A small flat index written only against Semdis.Abstractions, with one optional one-line mistake.</summary>
public sealed class ListIndex(int dimensions, Bug bug) : IVectorIndex
{
    private readonly List<float[]> _vectors = [];

    public int Dimensions => dimensions;
    public int Count => _vectors.Count;
    public int Add(float[] unitVector) { _vectors.Add(unitVector); return _vectors.Count - 1; }
    public void Replace(int slot, float[] unitVector) { if (bug != Bug.ReplaceIgnored) { _vectors[slot] = unitVector; } }
    public void Clear() => _vectors.Clear();

    public int RemoveAt(int slot)
    {
        int last = _vectors.Count - 1;
        if (bug == Bug.RemoveAtForgetsToMoveLast) { _vectors.RemoveAt(slot); } // List.RemoveAt shifts; the contract says swap
        else { _vectors[slot] = _vectors[last]; _vectors.RemoveAt(last); }
        return slot == last ? -1 : last;
    }

    public bool TryFindBest(ReadOnlySpan<float> query, float queryNorm, float minScore, ReadOnlySpan<long> expiresAtTimestamps, long now, out VectorMatch best)
    {
        int slot = -1;
        float top = float.NegativeInfinity;
        for (int i = 0; i < _vectors.Count; i++)
        {
            if (bug != Bug.IgnoresExpiry && now >= expiresAtTimestamps[i]) { continue; }
            float dot = 0f;
            for (int d = 0; d < dimensions; d++) { dot += query[d] * _vectors[i][d]; }
            if (dot > top) { (slot, top) = (i, dot); }
        }

        float score = bug == Bug.IgnoresQueryNorm ? top : top / queryNorm;
        score = score >= 1f - 1e-5f ? 1f : score;
        best = new VectorMatch(slot, score);
        return slot >= 0 && score >= minScore;
    }
}

public sealed class ListIndexFactory(Bug bug) : IVectorIndexFactory
{
    public IVectorIndex Create(int dimensions) => new ListIndex(dimensions, bug);
}
