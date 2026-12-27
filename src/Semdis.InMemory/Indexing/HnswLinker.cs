using System.Runtime.InteropServices;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Indexing;

/// <summary>
/// Decides which nodes of a graph are linked. Two rules hold on every level after every change: no node has more links than its limit, and
/// every node can be reached from every other. For the second, a link is only given up when its two nodes stay connected through a third.
/// </summary>
internal sealed class HnswLinker(HnswNodes nodes, HnswLayout layout)
{
    /// <summary>Links a new node to the near nodes found for it, leaving out those that a nearer one already leads to.</summary>
    /// <param name="node">The new node.</param>
    /// <param name="candidates">The near nodes, best first.</param>
    /// <param name="level">The level.</param>
    public void Connect(int node, ReadOnlySpan<ScoredNode> candidates, int level)
    {
        Span<int> chosen = stackalloc int[layout.MaxLinks];
        int count = 0;
        foreach (ScoredNode candidate in candidates)
        {
            if (count == chosen.Length)
            {
                break;
            }

            if (AddsDirection(candidate, chosen[..count]))
            {
                chosen[count++] = candidate.Node;
            }
        }

        foreach (int other in chosen[..count])
        {
            Connect(node, other, level, areConnected: !nodes.GetLinks(node, level).IsEmpty);
        }
    }

    /// <summary>Takes a node out of a level and closes the gap between its neighbours. Allocates nothing.</summary>
    /// <param name="node">The node to take out.</param>
    /// <param name="level">The level.</param>
    public void Disconnect(int node, int level)
    {
        Span<int> neighbours = stackalloc int[layout.Limit(level)];
        ReadOnlySpan<int> links = nodes.GetLinks(node, level);
        links.CopyTo(neighbours);
        neighbours = neighbours[..links.Length];
        foreach (int neighbour in neighbours)
        {
            nodes.Unlink(node, neighbour, level);
        }

        Reconnect(neighbours, level);
    }

    /// <summary>
    /// Links the neighbours of a removed node to each other, the nearest pairs first: always where that node may have been the only connection
    /// between the two, and otherwise where an insert would have linked them, as far as they have room.
    /// </summary>
    private void Reconnect(ReadOnlySpan<int> neighbours, int level)
    {
        // Neighbours with the same number are known to be connected.
        Span<int> groups = stackalloc int[neighbours.Length];
        Span<Pair> pairs = stackalloc Pair[neighbours.Length * (neighbours.Length - 1) / 2];
        pairs = pairs[..FindUnlinkedPairs(neighbours, groups, pairs, level)];
        pairs.Sort(static (x, y) => y.Score.CompareTo(x.Score));
        foreach (Pair pair in pairs)
        {
            int first = neighbours[pair.First];
            int second = neighbours[pair.Second];
            if (groups[pair.First] != groups[pair.Second])
            {
                Connect(first, second, level, areConnected: false);
                groups.Replace(groups[pair.First], groups[pair.Second]);
            }
            else if (nodes.HasRoom(first, level) && nodes.HasRoom(second, level) && !nodes.AreLinked(first, second, level)
                && AddsDirection(new ScoredNode(pair.Score, second), nodes.GetLinks(first, level))
                && AddsDirection(new ScoredNode(pair.Score, first), nodes.GetLinks(second, level)))
            {
                nodes.Link(first, second, level);
            }
        }
    }

    /// <summary>Compares the neighbours that are not linked to each other, and gives those that are the same number in <paramref name="groups"/>.</summary>
    private int FindUnlinkedPairs(ReadOnlySpan<int> neighbours, Span<int> groups, Span<Pair> pairs, int level)
    {
        for (int i = 0; i < groups.Length; i++)
        {
            groups[i] = i;
        }

        int count = 0;
        for (int first = 0; first < neighbours.Length; first++)
        {
            float[] vector = nodes.GetVector(neighbours[first]);
            for (int second = first + 1; second < neighbours.Length; second++)
            {
                if (nodes.AreLinked(neighbours[first], neighbours[second], level))
                {
                    groups.Replace(groups[first], groups[second]);
                }
                else
                {
                    pairs[count++] = new Pair(nodes.Score(vector, neighbours[second]), (ushort)first, (ushort)second);
                }
            }
        }

        return count;
    }

    /// <summary>
    /// Whether a link from a node to the candidate leads somewhere its other links do not: the candidate is nearer to the node than to any of them.
    /// </summary>
    private bool AddsDirection(ScoredNode candidate, ReadOnlySpan<int> links)
    {
        float[] vector = nodes.GetVector(candidate.Node);
        foreach (int other in links)
        {
            if (nodes.Score(vector, other) > candidate.Score)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Links two nodes and brings both back to their limits. If they are connected already, that may cost the new link itself.</summary>
    private void Connect(int first, int second, int level, bool areConnected)
    {
        if (nodes.AreLinked(first, second, level))
        {
            return;
        }

        nodes.Link(first, second, level);
        Shrink(first, areConnected ? second : HnswNodes.None, level);
        Shrink(second, areConnected ? first : HnswNodes.None, level);
    }

    /// <summary>
    /// Brings a node back to its limit. When none of its links is spare, its farthest neighbour is handed to another neighbour, which may then
    /// have to do the same; that keeps them connected. It ends at a node with a spare link or room, or where the way comes back to itself: a link
    /// that closes a circle is spare.
    /// </summary>
    /// <param name="node">The node.</param>
    /// <param name="lastResort">A neighbour that is spare too, but only if no other is; or <see cref="HnswNodes.None"/>.</param>
    /// <param name="level">The level.</param>
    private void Shrink(int node, int lastResort, int level)
    {
        Span<ScoredNode> neighbours = stackalloc ScoredNode[layout.Limit(level) + 1];
        Span<int> way = stackalloc int[InMemoryConstants.HnswIndex.MaxHandovers];
        int handovers = 0;
        while (nodes.IsOverLimit(node, level))
        {
            Rank(node, neighbours, level);
            int spare = FindSpare(node, neighbours, way[..handovers], level);
            if (spare == HnswNodes.None)
            {
                spare = handovers == way.Length ? neighbours[0].Node : lastResort;
            }

            if (spare != HnswNodes.None)
            {
                nodes.Unlink(node, spare, level);
                return;
            }

            // The neighbour the link came from is the only one on the way, so handing over any other keeps the way whole.
            int previous = handovers == 0 ? HnswNodes.None : way[handovers - 1];
            int farthest = neighbours[0].Node == previous ? neighbours[1].Node : neighbours[0].Node;
            int heir = FindHeir(farthest, previous, neighbours, level);
            nodes.Unlink(node, farthest, level);
            nodes.Link(heir, farthest, level);
            way[handovers++] = node;
            node = heir;
        }
    }

    /// <summary>Fills <paramref name="neighbours"/> with the neighbours of a node, the farthest first.</summary>
    private void Rank(int node, Span<ScoredNode> neighbours, int level)
    {
        float[] vector = nodes.GetVector(node);
        ReadOnlySpan<int> links = nodes.GetLinks(node, level);
        for (int i = 0; i < links.Length; i++)
        {
            neighbours[i] = new ScoredNode(nodes.Score(vector, links[i]), links[i]);
        }

        neighbours.Sort(static (x, y) => x.Score.CompareTo(y.Score));
    }

    /// <summary>
    /// Finds the neighbour to give up: the farthest that is linked to, and nearer to, another neighbour, or else the farthest that is linked to
    /// another at all, or is on the way here. Either way it can still be reached.
    /// </summary>
    private int FindSpare(int node, ReadOnlySpan<ScoredNode> neighbours, ReadOnlySpan<int> way, int level)
    {
        int spare = HnswNodes.None;
        ReadOnlySpan<int> links = nodes.GetLinks(node, level);
        foreach (ScoredNode neighbour in neighbours)
        {
            foreach (int shared in nodes.GetLinks(neighbour.Node, level))
            {
                if (!links.Contains(shared))
                {
                    continue;
                }

                if (nodes.Score(nodes.GetVector(shared), neighbour.Node) >= neighbour.Score)
                {
                    return neighbour.Node;
                }

                spare = spare == HnswNodes.None ? neighbour.Node : spare;
            }

            // The last node on the way is where the link came from; without another one before it there is no circle.
            if (spare == HnswNodes.None && !way.IsEmpty && way[..^1].Contains(neighbour.Node))
            {
                spare = neighbour.Node;
            }
        }

        return spare;
    }

    /// <summary>
    /// Finds the neighbour nearest to <paramref name="orphan"/>, among those with room if there are any. Not the one the link came from, and never one that
    /// is over its limit itself: that is the other end of a new link, waiting for its turn to shrink.
    /// </summary>
    private int FindHeir(int orphan, int previous, ReadOnlySpan<ScoredNode> neighbours, int level)
    {
        float[] vector = nodes.GetVector(orphan);
        (bool HasRoom, float Score, int Node) best = (false, float.NegativeInfinity, HnswNodes.None);
        foreach (ScoredNode neighbour in neighbours)
        {
            if (neighbour.Node == orphan || neighbour.Node == previous || nodes.IsOverLimit(neighbour.Node, level))
            {
                continue;
            }

            (bool HasRoom, float Score, int Node) next = (nodes.HasRoom(neighbour.Node, level), nodes.Score(vector, neighbour.Node), neighbour.Node);
            if (next.CompareTo(best) > 0)
            {
                best = next;
            }
        }

        return best.Node;
    }

    /// <summary>Two neighbours of a removed node, by position, and the score between them.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Pair(float Score, ushort First, ushort Second);
}
