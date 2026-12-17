using System.Numerics.Tensors;
using Semdis.InMemory.Constants;
using Semdis.InMemory.Interfaces;

namespace Semdis.InMemory.Indexing;

/// <summary>Cosine similarity over unit-length stored vectors, with rounding noise near 1 snapped to 1.</summary>
public readonly struct CosineUnitScorer : ISimilarityScorer
{
    /// <inheritdoc/>
    public static float Score(ReadOnlySpan<float> query, float[] unitVector) => TensorPrimitives.Dot(query, unitVector);

    /// <inheritdoc/>
    public static float Finish(float bestRawScore, float queryNorm)
    {
        float similarity = bestRawScore / queryNorm;
        if (similarity >= 1f - InMemoryConstants.Scoring.NearIdenticalTolerance)
        {
            return 1f;
        }

        return similarity < -1f ? -1f : similarity;
    }
}
