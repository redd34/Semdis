using System.Buffers;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Indexing;

/// <summary>
/// One walk through a graph towards the nodes nearest to a vector. It only reads the graph, and everything it writes is in pooled arrays of its own,
/// so many lookups can run at once.
/// </summary>
internal ref struct HnswSearch : IDisposable
{
    private readonly HnswNodes _nodes;
    private readonly HnswSlots _slots;
    private readonly ReadOnlySpan<float> _query;
    private readonly int _breadth;
    private readonly int _mostExpired;
    private readonly int _visitedLength;
    private readonly ulong[] _visited;
    private ScoredNodeHeap _open;
    private int _expired;

    // Scores are negated, so the worst of the results is on top.
    private ScoredNodeHeap _results;

    /// <summary>Initializes a new instance of the <see cref="HnswSearch"/> struct.</summary>
    /// <param name="nodes">The graph. A node added later must not be linked to a level before that level is searched.</param>
    /// <param name="slots">The slots of its nodes.</param>
    /// <param name="query">The vector to search for.</param>
    /// <param name="breadth">How many nodes to collect.</param>
    public HnswSearch(HnswNodes nodes, HnswSlots slots, ReadOnlySpan<float> query, int breadth)
    {
        _nodes = nodes;
        _slots = slots;
        _query = query;
        _breadth = breadth;
        _mostExpired = slots.Count / InMemoryConstants.HnswIndex.SlotsPerExpiredNode;
        _visitedLength = (nodes.IdCount + 63) / 64;
        _visited = ArrayPool<ulong>.Shared.Rent(_visitedLength);
        _open = new ScoredNodeHeap(InMemoryConstants.HnswIndex.InitialOpenNodes);
        _results = new ScoredNodeHeap(breadth + 1);
    }

    /// <summary>Finds the nodes nearest to the vector on one level, whether expired or not.</summary>
    /// <param name="entry">A node on <paramref name="highest"/>.</param>
    /// <param name="highest">The level to start on.</param>
    /// <param name="level">The level to look on.</param>
    /// <returns>The nodes, best first. Valid until the next search.</returns>
    public ReadOnlySpan<ScoredNode> FindNearest(int entry, int highest, int level)
    {
        Span<ScoredNode> found = Collect(Descend(entry, highest, level), level, default, now: 0);
        found.Sort(static (x, y) => x.Score.CompareTo(y.Score));
        foreach (ref ScoredNode near in found)
        {
            near = near with { Score = -near.Score };
        }

        return found;
    }

    /// <summary>Goes from <paramref name="start"/> to the best node it can reach on each level, from the highest down.</summary>
    /// <param name="start">A node on <paramref name="highest"/>.</param>
    /// <param name="highest">The level to start on.</param>
    /// <param name="end">The level to stop at, which is not searched.</param>
    /// <returns>The best node found.</returns>
    public readonly int Descend(int start, int highest, int end)
    {
        int best = start;
        float bestScore = _nodes.Score(_query, start);
        for (int level = highest; level > end; level--)
        {
            int current;
            do
            {
                current = best;
                foreach (int next in _nodes.GetLinks(current, level))
                {
                    float score = _nodes.Score(_query, next);
                    if (score > bestScore)
                    {
                        (best, bestScore) = (next, score);
                    }
                }
            }
            while (best != current);
        }

        return best;
    }

    /// <summary>
    /// Collects the best nodes on one level. An expired node is walked through like any other but does not become a result, so the walk goes on
    /// until it has enough live ones. It gives up when it has met so many expired ones that a scan of every slot is the shorter way.
    /// </summary>
    /// <param name="start">A node on the level.</param>
    /// <param name="level">The level.</param>
    /// <param name="expiresAtTimestamps">When each slot expires; empty when no slot counts as expired.</param>
    /// <param name="now">The current timestamp.</param>
    /// <returns>The nodes, in no useful order, with their scores negated; none after giving up. Valid until the next search.</returns>
    public Span<ScoredNode> Collect(int start, int level, ReadOnlySpan<long> expiresAtTimestamps, long now)
    {
        _visited.AsSpan(0, _visitedLength).Clear();
        _open.Clear();
        _results.Clear();
        _expired = 0;
        Visit(start, expiresAtTimestamps, now);
        while (_open.Count > 0)
        {
            if (_expired > _mostExpired)
            {
                return [];
            }

            ScoredNode nearest = _open.Pop();
            if (_results.Count == _breadth && nearest.Score < -_results.Top.Score)
            {
                break;
            }

            foreach (int next in _nodes.GetLinks(nearest.Node, level))
            {
                Visit(next, expiresAtTimestamps, now);
            }
        }

        return _results.Items;
    }

    /// <summary>Gives the arrays back to the pool.</summary>
    public readonly void Dispose()
    {
        ArrayPool<ulong>.Shared.Return(_visited);
        _open.Dispose();
        _results.Dispose();
    }

    private void Visit(int node, ReadOnlySpan<long> expiresAtTimestamps, long now)
    {
        ref ulong word = ref _visited[node >> 6];
        ulong bit = 1UL << node;
        if ((word & bit) != 0)
        {
            return;
        }

        word |= bit;
        float score = _nodes.Score(_query, node);
        if (_results.Count == _breadth && score <= -_results.Top.Score)
        {
            return;
        }

        _open.Push(new ScoredNode(score, node));
        if (_slots.FindFirstLive(node, expiresAtTimestamps, now) == HnswNodes.None)
        {
            _expired++;
            return;
        }

        _results.Push(new ScoredNode(-score, node));
        if (_results.Count > _breadth)
        {
            _results.Pop();
        }
    }
}
