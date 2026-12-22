using System.Runtime.InteropServices;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Indexing;

/// <summary>How vectors of one length are split and stored by the two-step index.</summary>
/// <param name="Dimensions">The vector length.</param>
/// <param name="SliceLength">The dimensions in the slice, which is also its length in bytes.</param>
/// <param name="RestLength">The bytes of the rest: its dimensions, rounded up to <see cref="InMemoryConstants.TwoStepIndex.CodeAlignment"/>.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct TwoStepLayout(int Dimensions, int SliceLength, int RestLength)
{
    /// <summary>Gets the bytes of one compressed vector's codes.</summary>
    public int CodeLength => SliceLength + RestLength;

    /// <summary>Gets the memory the compressed copy of one vector takes, including its share of the block it is stored in.</summary>
    public long BytesPerVector =>
        (long)CodeLength + InMemoryConstants.TwoStepIndex.MeasurementBytes
        + (InMemoryConstants.TwoStepIndex.BlockOverheadBytes / InMemoryConstants.TwoStepIndex.RowsPerBlock);

    /// <summary>
    /// Gets how far below the limit a maximum must be before a vector is ruled out. The rounding error of a floating-point dot product
    /// grows with the vector length, so a fixed margin would not be a guarantee for long vectors. Twice the worst case of the original
    /// comparison: one unit roundoff per dimension for the dot product, and half of one for each vector's length.
    /// </summary>
    public float Margin => (Dimensions + InMemoryConstants.TwoStepIndex.CodeAlignment) * InMemoryConstants.TwoStepIndex.MarginPerDimension;

    /// <summary>Splits vectors of <paramref name="dimensions"/> components.</summary>
    /// <param name="dimensions">The vector length.</param>
    /// <param name="sliceDimensions">The wanted slice size, or <see langword="null"/> for one third. Ignored when it leaves no rest.</param>
    /// <param name="layout">The layout.</param>
    /// <returns><see langword="false"/> when the vectors are too short to gain anything.</returns>
    public static bool TryCreate(int dimensions, int? sliceDimensions, out TwoStepLayout layout)
    {
        const int alignment = InMemoryConstants.TwoStepIndex.CodeAlignment;
        if (dimensions < InMemoryConstants.TwoStepIndex.MinDimensions)
        {
            layout = default;
            return false;
        }

        int slice = sliceDimensions is { } wanted && wanted < dimensions
            ? wanted
            : (int)MathF.Round((float)dimensions / InMemoryConstants.TwoStepIndex.SliceDivisor / alignment) * alignment;
        int rest = (dimensions - slice + alignment - 1) / alignment * alignment;
        layout = new TwoStepLayout(dimensions, slice, rest);
        return true;
    }
}
