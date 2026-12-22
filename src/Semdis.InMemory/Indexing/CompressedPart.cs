using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Indexing;

/// <summary>
/// What is known about one compressed part (the slice or the rest) of a vector, besides its codes. Lengths are relative to the
/// whole vector, which counts as length 1.
/// </summary>
/// <param name="Step">What one unit of a code is worth.</param>
/// <param name="Error">The length of the difference between the part and its compressed version.</param>
/// <param name="Norm">The length of the part itself.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct CompressedPart(float Step, float Error, float Norm)
{
    /// <summary>Gets the measurements that never let a vector be ruled out, for a vector whose length is not 1.</summary>
    public static CompressedPart Unbounded => new(0f, InMemoryConstants.TwoStepIndex.Unbounded, InMemoryConstants.TwoStepIndex.Unbounded);

    /// <summary>Checks the assumption behind the rounding margin: that a vector, measured against the length its caller gave, has length 1.</summary>
    /// <param name="slice">The slice of the vector.</param>
    /// <param name="rest">The rest of the vector.</param>
    /// <returns><see langword="true"/> when the length is 1, up to a small tolerance.</returns>
    public static bool HaveUnitLength(in CompressedPart slice, in CompressedPart rest) =>
        MathF.Abs((slice.Norm * slice.Norm) + (rest.Norm * rest.Norm) - 1f) <= InMemoryConstants.TwoStepIndex.UnitLengthTolerance;

    /// <summary>Compresses <paramref name="values"/> to one signed byte each.</summary>
    /// <remarks>
    /// Everything is measured in units of the largest value, never in the caller's units. The shortest valid queries have a length near
    /// <c>1e-19</c>; with many dimensions their squared errors would all underflow to zero and make the maximum too low.
    /// </remarks>
    /// <param name="values">The part.</param>
    /// <param name="vectorNorm">The length of the whole vector.</param>
    /// <param name="codes">Receives the codes. Positions past the values are set to zero.</param>
    /// <returns>The measurements of the part.</returns>
    public static CompressedPart Compress(ReadOnlySpan<float> values, float vectorNorm, Span<sbyte> codes)
    {
        codes[values.Length..].Clear();
        float peak = MathF.Abs(TensorPrimitives.MaxMagnitude(values));
        float relativePeak = peak / vectorNorm;
        if (!(relativePeak > InMemoryConstants.TwoStepIndex.NegligiblePeak))
        {
            codes.Clear();
            return default; // too small to matter: the rounding margin covers it
        }

        float scale = InMemoryConstants.TwoStepIndex.MaxCode / peak;
        double squaredError = 0;
        double squaredValues = 0;
        for (int i = 0; i < values.Length; i++)
        {
            float scaled = values[i] * scale;
            float code = MathF.Round(scaled);
            float error = scaled - code;
            codes[i] = (sbyte)code;
            squaredError += error * error;
            squaredValues += scaled * scaled;
        }

        float step = relativePeak / InMemoryConstants.TwoStepIndex.MaxCode;
        return new CompressedPart(step, step * (float)Math.Sqrt(squaredError), step * (float)Math.Sqrt(squaredValues));
    }

    /// <summary>
    /// Gets the most this part of a query can contribute to the similarity with the same part of a stored vector, up to the rounding margin.
    /// Cauchy-Schwarz on <c>q.v = q'.v' + q'.(v - v') + (q - q').v</c>, where <c>'</c> marks the compressed version and <c>|q'|</c> is at most
    /// <c>|q| + |q - q'|</c>.
    /// </summary>
    /// <param name="stored">The stored part.</param>
    /// <param name="codeProduct">The dot product of the two parts' codes.</param>
    /// <returns>The maximum.</returns>
    public float MaxContribution(in CompressedPart stored, float codeProduct) =>
        (Step * stored.Step * codeProduct) + ((Norm + Error) * stored.Error) + (Error * stored.Norm);

    /// <summary>The same maximum for four stored vectors at once.</summary>
    /// <param name="storedSteps">The steps of the stored parts.</param>
    /// <param name="storedErrors">The errors of the stored parts.</param>
    /// <param name="storedNorms">The lengths of the stored parts.</param>
    /// <param name="codeProducts">The dot products of the codes.</param>
    /// <returns>The maximums.</returns>
    public Vector128<float> MaxContribution(Vector128<float> storedSteps, Vector128<float> storedErrors, Vector128<float> storedNorms, Vector128<float> codeProducts) =>
        (Step * storedSteps * codeProducts) + ((Norm + Error) * storedErrors) + (Error * storedNorms);
}
