using Semdis.Abstractions.Indexing;
using Semdis.Abstractions.Interfaces;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Indexing;

/// <summary>
/// An approximate index over the vectors of one partition: a graph of links between near vectors (HNSW). A lookup follows the links instead of
/// comparing every vector, so its time hardly grows with the scope. It can miss the best match; the score of what it returns is exact, equal to the one
/// <see cref="FlatVectorIndex{TScorer}"/> over <see cref="CosineUnitScorer"/> reports for that slot.
/// </summary>
/// <remarks>
/// <para>
/// A scope below the minimum size has no graph and is scanned, with exact answers. From that size each write links a few of the vectors that are
/// not linked yet, so no single write pays for them all, and lookups scan until the graph is complete. The graph is dropped below half that size.
/// A lookup also scans when it meets too many expired vectors in the graph, so expired ones cannot make it much slower than a scan.
/// </para>
/// <para>
/// Removing a vector takes it out of the graph at once and links its neighbours to each other. Nothing is left behind and the graph is never rebuilt.
/// </para>
/// </remarks>
public class HnswVectorIndex : IVectorIndex
{
    private readonly FlatVectorIndex<CosineUnitScorer> _flat;
    private readonly HnswLayout _layout;
    private readonly int _minEntries;
    private readonly int _buildCandidates;
    private readonly int _searchCandidates;
    private HnswGraph? _graph;

    // Every slot before this one is in the graph, and it is the end of the index when they all are.
    private int _firstUnlinked;

    /// <summary>Initializes a new instance of the <see cref="HnswVectorIndex"/> class.</summary>
    /// <param name="dimensions">The vector length.</param>
    /// <param name="options">Valid settings.</param>
    internal HnswVectorIndex(int dimensions, HnswIndexOptions options)
    {
        _flat = new FlatVectorIndex<CosineUnitScorer>(dimensions);
        _layout = new HnswLayout(options.MaxLinks);
        _minEntries = options.MinEntries;
        _buildCandidates = options.BuildCandidates;
        _searchCandidates = options.SearchCandidates;
    }

    /// <inheritdoc/>
    public int Dimensions => _flat.Dimensions;

    /// <inheritdoc/>
    public int Count => _flat.Count;

    /// <summary>Gets the graph, or <see langword="null"/> while the scope is too small for one.</summary>
    internal HnswGraph? Graph => _graph;

    /// <summary>Gets a value indicating whether every vector is in the graph, so lookups use it.</summary>
    internal bool IsGraphComplete => _graph is { } graph && graph.Count == Count;

    /// <summary>Gets the slot at which the next write starts to look for vectors that are not in the graph.</summary>
    internal int FirstUnlinked => _firstUnlinked;

    /// <inheritdoc/>
    public int Add(float[] unitVector)
    {
        ThrowIfWrongLength(unitVector, nameof(unitVector));
        int slot = _flat.Add(unitVector);
        LinkSome();
        return slot;
    }

    /// <inheritdoc/>
    public void Replace(int slot, float[] unitVector)
    {
        ThrowIfNoSuchSlot(slot);
        ThrowIfWrongLength(unitVector, nameof(unitVector));
        Unlink(slot);
        _flat.Replace(slot, unitVector);
        _firstUnlinked = Math.Min(_firstUnlinked, slot);
        LinkSome();
    }

    /// <inheritdoc/>
    public int RemoveAt(int slot)
    {
        ThrowIfNoSuchSlot(slot);
        Unlink(slot);
        int moved = _flat.RemoveAt(slot);
        if (moved >= 0 && _graph is { } graph && graph.Contains(moved))
        {
            graph.Move(moved, slot);
        }
        else if (moved >= 0)
        {
            _firstUnlinked = Math.Min(_firstUnlinked, slot);
        }

        if (2L * Count < _minEntries)
        {
            DropGraph();
        }

        SkipLinked();
        return moved;
    }

    /// <inheritdoc/>
    public void Clear()
    {
        _flat.Clear();
        DropGraph();
    }

    /// <inheritdoc/>
    public bool TryFindBest(ReadOnlySpan<float> query, float queryNorm, float minScore, ReadOnlySpan<long> expiresAtTimestamps, long now, out VectorMatch best)
    {
        ThrowIfWrongLength(query, nameof(query));
        if (!IsGraphComplete || !_graph!.TryFindBest(query, _searchCandidates, expiresAtTimestamps, now, out int slot, out float raw))
        {
            return _flat.TryFindBest(query, queryNorm, minScore, expiresAtTimestamps, now, out best);
        }

        float similarity = CosineUnitScorer.Finish(raw, queryNorm);
        bool found = similarity >= minScore;
        best = found ? new VectorMatch(slot, similarity) : default;
        return found;
    }

    /// <summary>
    /// Links the next few vectors that are not in the graph. Running out of memory must not fail the write: the graph is given up instead,
    /// lookups scan, and later writes build it again.
    /// </summary>
    private void LinkSome()
    {
        if (_graph is null && Count < _minEntries)
        {
            return;
        }

        try
        {
            _graph ??= new HnswGraph(_flat, _layout, _buildCandidates);
            for (int linked = 0; linked < InMemoryConstants.HnswIndex.LinkedPerWrite && !IsGraphComplete; _firstUnlinked++)
            {
                if (!_graph.Contains(_firstUnlinked))
                {
                    _graph.Add(_firstUnlinked);
                    linked++;
                }
            }

            SkipLinked();
        }
        catch (OutOfMemoryException)
        {
            DropGraph();
        }
    }

    /// <summary>Takes a slot out of the graph, if it is there.</summary>
    private void Unlink(int slot)
    {
        if (_graph is { } graph && graph.Contains(slot))
        {
            graph.Remove(slot);
        }
    }

    /// <summary>
    /// Once every vector is linked, only a new slot can need links. Without this, the next write would look at every slot after the last one that changed.
    /// </summary>
    private void SkipLinked()
    {
        if (IsGraphComplete)
        {
            _firstUnlinked = Count;
        }
    }

    private void DropGraph()
    {
        _graph = null;
        _firstUnlinked = 0;
    }

    /// <summary>Stops a vector of another length before anything changes.</summary>
    private void ThrowIfWrongLength(ReadOnlySpan<float> vector, string paramName)
    {
        if (vector.Length != Dimensions)
        {
            throw new ArgumentException(InMemoryConstants.Messages.IndexVectorLength, paramName);
        }
    }

    private void ThrowIfNoSuchSlot(int slot)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, Count);
    }
}
