using System.Runtime.Intrinsics;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Indexing;

/// <summary>
/// The compressed copies of one scope's vectors, in fixed-size blocks: growing never copies existing rows or needs both copies at once,
/// and only the end of the last block is unused.
/// </summary>
internal sealed class CompressedVectors(TwoStepLayout layout)
{
    private readonly List<Block> _blocks = [];

    /// <summary>Gets the number of blocks held.</summary>
    public int BlockCount => _blocks.Count;

    /// <summary>Gets the number of blocks the list has room for.</summary>
    public int BlockCapacity => _blocks.Capacity;

    /// <summary>Gets a block. Row <c>i</c> of block <c>b</c> is slot <c>b * RowsPerBlock + i</c>.</summary>
    /// <param name="index">The block number.</param>
    /// <returns>The block.</returns>
    public Block GetBlock(int index) => _blocks[index];

    /// <summary>Compresses a vector into <paramref name="slot"/>, which is an existing slot or the next free one. Allocates before it changes anything.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="unitVector">The vector.</param>
    public void Write(int slot, ReadOnlySpan<float> unitVector)
    {
        (int block, int row) = Math.DivRem(slot, layout.RowsPerBlock);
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
        (int fromBlock, int fromRow) = Math.DivRem(from, layout.RowsPerBlock);
        (int toBlock, int toRow) = Math.DivRem(to, layout.RowsPerBlock);
        _blocks[toBlock].CopyRow(toRow, _blocks[fromBlock], fromRow);
    }

    /// <summary>Releases the blocks that <paramref name="count"/> vectors do not need, and most of the list that held them.</summary>
    /// <param name="count">The number of vectors held.</param>
    public void Trim(int count)
    {
        int needed = (count + layout.RowsPerBlock - 1) / layout.RowsPerBlock;
        _blocks.RemoveRange(needed, _blocks.Count - needed);
        if (_blocks.Capacity > InMemoryConstants.TwoStepIndex.SmallBlockList && needed < _blocks.Capacity / 4)
        {
            try
            {
                _blocks.Capacity /= 2;
            }
            catch (OutOfMemoryException)
            {
                // Removing must not fail. The larger list still works, and the next removal tries again.
            }
        }
    }

    /// <summary>A fixed number of rows. Each kind of value sits together, because the first step reads little of a row and compares many rows at once.</summary>
    internal sealed class Block(TwoStepLayout layout)
    {
        private readonly sbyte[] _sliceCodes = new sbyte[layout.RowsPerBlock * layout.SliceLength];
        private readonly sbyte[] _restCodes = new sbyte[layout.RowsPerBlock * layout.RestLength];
        private readonly float[] _sliceSteps = new float[layout.RowsPerBlock];
        private readonly float[] _sliceErrors = new float[layout.RowsPerBlock];
        private readonly float[] _sliceNorms = new float[layout.RowsPerBlock];
        private readonly float[] _restSteps = new float[layout.RowsPerBlock];
        private readonly float[] _restErrors = new float[layout.RowsPerBlock];
        private readonly float[] _restNorms = new float[layout.RowsPerBlock];

        /// <summary>Compresses a vector into a row. One that is not unit length is marked so it always gets the full comparison.</summary>
        /// <param name="row">The row.</param>
        /// <param name="unitVector">The vector.</param>
        public void Write(int row, ReadOnlySpan<float> unitVector)
        {
            CompressedPart slice = CompressedPart.Compress(unitVector[..layout.SliceLength], 1f, _sliceCodes.AsSpan(row * layout.SliceLength, layout.SliceLength));
            CompressedPart rest = CompressedPart.Compress(unitVector[layout.SliceLength..], 1f, _restCodes.AsSpan(row * layout.RestLength, layout.RestLength));
            if (!CompressedPart.HaveUnitLength(slice, rest))
            {
                slice = rest = CompressedPart.Unbounded;
            }

            (_sliceSteps[row], _sliceErrors[row], _sliceNorms[row]) = slice;
            (_restSteps[row], _restErrors[row], _restNorms[row]) = rest;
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
            Span<int> products = stackalloc int[layout.RowsPerBlock];
            SignedByteDotProduct.Compute(query.SliceCodes, _sliceCodes, products);
            ulong possible = 0;
            for (int row = 0; row < layout.RowsPerBlock; row += Vector128<float>.Count)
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
