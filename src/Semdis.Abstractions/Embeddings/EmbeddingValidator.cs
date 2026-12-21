using System.Numerics.Tensors;
using Semdis.Abstractions.Constants;

namespace Semdis.Abstractions.Embeddings;

/// <summary>
/// Validates and normalizes embedding vectors. Every store uses these rules, so all stores reject the same vectors with the
/// same messages and keep the same unit-length copy.
/// </summary>
public static class EmbeddingValidator
{
    /// <summary>
    /// Validates <paramref name="embedding"/> against the scope's dimensions and returns its
    /// Euclidean norm.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The vector has the wrong number of dimensions, contains NaN or infinity, is zero, or its
    /// squared magnitude cannot be represented as a normal single-precision value.
    /// </exception>
    /// <param name="embedding">The vector to check.</param>
    /// <param name="dimensions">The number of components the scope requires (<c>CacheScope.EmbeddingDimensions</c>).</param>
    /// <param name="paramName">The parameter name to report in the exception.</param>
    /// <returns>The Euclidean norm, a positive normal value.</returns>
    public static float GetValidatedNorm(ReadOnlySpan<float> embedding, int dimensions, string paramName)
    {
        if (embedding.Length != dimensions)
        {
            throw new ArgumentException(
                $"The embedding has {embedding.Length} dimensions but the scope requires {dimensions}.",
                paramName);
        }

        // The sum of squares is NaN if any component is NaN, and infinite if any component is
        // infinite or the magnitude overflows. It is zero, or subnormal, for zero vectors and for
        // vectors too small to normalize accurately. IsNormal rejects all of these in one test.
        // Taking the square root first can hide a subnormal sum that has already lost precision.
        float squaredNorm = TensorPrimitives.SumOfSquares(embedding);
        if (!float.IsNormal(squaredNorm))
        {
            throw new ArgumentException(
                !float.IsFinite(squaredNorm)
                    ? AbstractionsConstants.Messages.EmbeddingNotFinite
                    : AbstractionsConstants.Messages.EmbeddingZeroOrTooSmall,
                paramName);
        }

        return MathF.Sqrt(squaredNorm);
    }

    /// <summary>
    /// Validates <paramref name="embedding"/> and returns a new unit-length copy of it.
    /// </summary>
    /// <exception cref="ArgumentException">The vector is invalid; see <see cref="GetValidatedNorm"/>.</exception>
    /// <param name="embedding">The vector to check and copy. It is not modified.</param>
    /// <param name="dimensions">The number of components the scope requires (<c>CacheScope.EmbeddingDimensions</c>).</param>
    /// <param name="paramName">The parameter name to report in the exception.</param>
    /// <returns>A new array holding <paramref name="embedding"/> divided by its norm.</returns>
    public static float[] CreateNormalizedCopy(ReadOnlySpan<float> embedding, int dimensions, string paramName)
    {
        float norm = GetValidatedNorm(embedding, dimensions, paramName);
        float[] normalized = new float[embedding.Length];
        TensorPrimitives.Divide(embedding, norm, normalized);
        return normalized;
    }
}
