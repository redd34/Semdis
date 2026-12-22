namespace Semdis.InMemory.Indexing;

/// <summary>A query compressed the way stored vectors are.</summary>
internal readonly ref struct CompressedQuery
{
    /// <summary>Initializes a new instance of the <see cref="CompressedQuery"/> struct.</summary>
    /// <param name="layout">How vectors are split.</param>
    /// <param name="query">The query, not necessarily unit length.</param>
    /// <param name="queryNorm">The length of the query.</param>
    /// <param name="buffer">Holds the codes; at least <see cref="TwoStepLayout.CodeLength"/> long.</param>
    public CompressedQuery(in TwoStepLayout layout, ReadOnlySpan<float> query, float queryNorm, Span<sbyte> buffer)
    {
        Span<sbyte> sliceCodes = buffer[..layout.SliceLength];
        Span<sbyte> restCodes = buffer.Slice(layout.SliceLength, layout.RestLength);
        Slice = CompressedPart.Compress(query[..layout.SliceLength], queryNorm, sliceCodes);
        Rest = CompressedPart.Compress(query[layout.SliceLength..], queryNorm, restCodes);
        SliceCodes = sliceCodes;
        RestCodes = restCodes;
    }

    /// <summary>Gets a value indicating whether the given length was right, so the maximums can be trusted.</summary>
    public bool HasUnitLength => CompressedPart.HaveUnitLength(Slice, Rest);

    /// <summary>Gets the codes of the slice.</summary>
    public ReadOnlySpan<sbyte> SliceCodes { get; }

    /// <summary>Gets the codes of the rest.</summary>
    public ReadOnlySpan<sbyte> RestCodes { get; }

    /// <summary>Gets the measurements of the slice.</summary>
    public CompressedPart Slice { get; }

    /// <summary>Gets the measurements of the rest.</summary>
    public CompressedPart Rest { get; }
}
