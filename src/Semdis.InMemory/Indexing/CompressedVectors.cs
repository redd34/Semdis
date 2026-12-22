using System.Runtime.Intrinsics;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Indexing;

/// <summary>
/// The compressed copies of one scope's vectors, in fixed-size blocks: growing never copies existing rows or needs both copies at once,
/// and at most one partly filled and one spare block per scope are unused.
/// </summary>
internal sealed class CompressedVectors(TwoStepLayout layout)
{
    private const int RowsPerBlock = InMemoryConstants.TwoStepIndex.RowsPerBlock;

    private readonly List<Block> _blocks = [];

    /// <summary>Gets the number of blocks held, the spare one included.</summary>
    public int BlockCount => _blocks.Count;

    /// <summary>Gets a block. Row <c>i</c> of block <c>b</c> is slot <c>b * RowsPerBlock + i</c>.</summary>
    /// <param name="index">The block number.</param>
    /// <returns>The block.</returns>
    public Block GetBlock(int index) => _blocks[index];

    /// <summary>Compresses a vector into <paramref name="slot"/>, which is an existing slot or the next free one. Allocates before it changes anything.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="unitVector">The vector.</param>
    public void Write(int slot, ReadOnlySpan<float> unitVector)
    {
        (int block, int row) = Math.DivRem(slot, RowsPerBlock);
        if (block == _blocks.Count)
        {
            _blocks.Add(new Block(layout));
        }

        _blocks[block].Write(row, unitVector);
    }

    /// <summary>Copies the row of <paramref name="from"/> over the row of <paramref name="to"/>.</summary>
    /// <param name="from">The slot to copy.</param>
    /// <param name="to">The slot to overwrite.</param>
    public void Copy(int from, int to)
    {
        (int fromBlock, int fromRow) = Math.DivRem(from, RowsPerBlock);
        (int toBlock, int toRow) = Math.DivRem(to, RowsPerBlock);
        _blocks[toBlock].CopyRow(toRow, _blocks[fromBlock], fromRow);
    }

    /// <summary>Releases the blocks <paramref name="count"/> vectors do not need, except one, so a scope at a block boundary does not allocate over and over.</summary>
    /// <param name="count">The number of vectors held.</param>
    public void Trim(int count)
    {
        int keep = ((count + RowsPerBlock - 1) / RowsPerBlock) + 1;
        if (_blocks.Count > keep)
        {
            _blocks.RemoveRange(keep, _blocks.Count - keep);
        }
    }

    /// <summary>A fixed number of rows. Each kind of value sits together, because the first step reads little of a row and compares many rows at once.</summary>
    internal sealed class Block(TwoStepLayout layout)
    {
        private readonly sbyte[] _sliceCodes = new sbyte[RowsPerBlock * layout.SliceLength];
        private readonly sbyte[] _restCodes = new sbyte[RowsPerBlock * layout.RestLength];
        private readonly float[] _sliceSteps = new float[RowsPerBlock];
        private readonly float[] _sliceErrors = new float[RowsPerBlock];
        private readonly float[] _sliceNorms = new float[RowsPerBlock];
        private readonly float[] _restSteps = new float[RowsPerBlock];
        private readonly float[] _restErrors = new float[RowsPerBlock];
        private readonly float[] _restNorms = new float[RowsPerBlock];

        /// <summary>Compresses a vector into a row.</summary>
        /// <param name="row">The row.</param>
        /// <param name="unitVector">The vector.</param>
        public void Write(int row, ReadOnlySpan<float> unitVector)
        {
            (_sliceSteps[row], _sliceErrors[row], _sliceNorms[row]) =
                CompressedPart.Compress(unitVector[..layout.SliceLength], 1f, _sliceCodes.AsSpan(row * layout.SliceLength, layout.SliceLength));
            (_restSteps[row], _restErrors[row], _restNorms[row]) =
                CompressedPart.Compress(unitVector[layout.SliceLength..], 1f, _restCodes.AsSpan(row * layout.RestLength, layout.RestLength));
        }

        /// <summary>Overwrites a row with a row of another block, or of this one.</summary>
        /// <param name="row">The row to overwrite.</param>
        /// <param name="source">The block to copy from.</param>
        /// <param name="sourceRow">The row to copy.</param>
        public void CopyRow(int row, Block source, int sourceRow)
        {
            source._sliceCodes.AsSpan(sourceRow * layout.SliceLength, layout.SliceLength).CopyTo(_sliceCodes.AsSpan(row * layout.SliceLength));
            source._restCodes.AsSpan(sourceRow * layout.RestLength, layout.RestLength).CopyTo(_restCodes.AsSpan(row * layout.RestLength));
            _sliceSteps[row] = source._sliceSteps[sourceRow];
            _sliceErrors[row] = source._sliceErrors[sourceRow];
            _sliceNorms[row] = source._sliceNorms[sourceRow];
            _restSteps[row] = source._restSteps[sourceRow];
            _restErrors[row] = source._restErrors[sourceRow];
            _restNorms[row] = source._restNorms[sourceRow];
        }

        /// <summary>
        /// Step 1 for every row: finds the rows whose maximum, from the slice and the length of the rest, reaches <paramref name="limit"/>.
        /// It never branches on a row's outcome, because near the threshold that is a coin toss and a wrong guess costs more than the comparison.
        /// </summary>
        /// <param name="query">The compressed query.</param>
        /// <param name="limit">The limit, with the margin taken off.</param>
        /// <param name="sliceMaximums">Receives the most each row's slice can contribute, for step 2.</param>
        /// <returns>One bit per row, the lowest for row 0. Rows never written may be set.</returns>
        public ulong FindPossible(in CompressedQuery query, float limit, Span<float> sliceMaximums)
        {
            Span<int> products = stackalloc int[RowsPerBlock];
            SignedByteDotProduct.Compute(query.SliceCodes, _sliceCodes, products);
            ulong possible = 0;
            for (int row = 0; row < RowsPerBlock; row += Vector128<float>.Count)
            {
                Vector128<float> slice = query.Slice.MaxContribution(
                    Vector128.Create<float>(_sliceSteps.AsSpan(row)),
                    Vector128.Create<float>(_sliceErrors.AsSpan(row)),
                    Vector128.Create<float>(_sliceNorms.AsSpan(row)),
                    Vector128.ConvertToSingle(Vector128.Create<int>(products[row..])));
                slice.CopyTo(sliceMaximums[row..]);
                Vector128<float> most = slice + (query.Rest.Norm * Vector128.Create<float>(_restNorms.AsSpan(row)));
                possible |= (ulong)Vector128.GreaterThanOrEqual(most, Vector128.Create(limit)).ExtractMostSignificantBits() << row;
            }

            return possible;
        }

        /// <summary>Step 2 for one row: the most the compressed rest can contribute.</summary>
        /// <param name="query">The compressed query.</param>
        /// <param name="row">The row.</param>
        /// <returns>The maximum.</returns>
        public float RestMaximum(in CompressedQuery query, int row)
        {
            int product = 0;
            SignedByteDotProduct.Compute(query.RestCodes, _restCodes.AsSpan(row * layout.RestLength, layout.RestLength), new Span<int>(ref product));
            return query.Rest.MaxContribution(new CompressedPart(_restSteps[row], _restErrors[row], _restNorms[row]), product);
        }
    }
}
