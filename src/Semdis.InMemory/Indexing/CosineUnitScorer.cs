using System.Numerics.Tensors;

namespace Semdis.InMemory;

/// <summary>Cosine similarity over unit-length stored vectors, with rounding noise near 1 snapped to 1.</summary>
public readonly struct CosineUnitScorer : ISimilarityScorer
{
    /// <summary>Scores this close to 1 are reported as exactly 1 (absorbs float rounding).</summary>
    internal const float NearIdenticalTolerance = 1e-5f;

    /// <inheritdoc/>
    public static float Score(ReadOnlySpan<float> query, float[] unitVector) => TensorPrimitives.Dot(query, unitVector);

    /// <inheritdoc/>
    public static float Finish(float bestRawScore, float queryNorm)
    {
        float similarity = bestRawScore / queryNorm;
        if (similarity >= 1f - NearIdenticalTolerance)
        {
            return 1f;
        }

        return similarity < -1f ? -1f : similarity;
    }
}
