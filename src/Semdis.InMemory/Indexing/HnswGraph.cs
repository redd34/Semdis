using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Indexing;

/// <summary>
/// A hierarchical navigable small world graph (Malkov and Yashunin, 2016) over the vectors of a flat index: every node is on level 0, and each level above
/// holds a random share of the one below. A search crosses the sparse levels quickly and then looks around on level 0.
/// </summary>
internal sealed class HnswGraph
{
    private readonly FlatVectorIndex<CosineUnitScorer> _vectors;
    private readonly int _buildCandidates;
    private readonly HnswLinker _linker;
    private readonly double _levelFactor;
    private uint _randomState = InMemoryConstants.HnswIndex.LevelSeed;

    /// <summary>Initializes a new instance of the <see cref="HnswGraph"/> class.</summary>
    /// <param name="vectors">The vectors.</param>
    /// <param name="layout">The link limits.</param>
    /// <param name="buildCandidates">How many near nodes to choose the links of a new node from.</param>
    public HnswGraph(FlatVectorIndex<CosineUnitScorer> vectors, HnswLayout layout, int buildCandidates)
    {
        _vectors = vectors;
        _buildCandidates = buildCandidates;
        Nodes = new HnswNodes(layout, vectors);
        _linker = new HnswLinker(Nodes, layout);
        Slots = new HnswSlots(Nodes);
        _levelFactor = 1 / Math.Log(layout.MaxLinks);
    }

    /// <summary>Gets the nodes.</summary>
    public HnswNodes Nodes { get; }

    /// <summary>Gets which slots the nodes stand for.</summary>
    public HnswSlots Slots { get; }

    /// <summary>Gets the node every search starts from: one on the highest level, or <see cref="HnswNodes.None"/> in an empty graph.</summary>
    public int Entry { get; private set; } = HnswNodes.None;

    /// <summary>Gets the number of slots in the graph.</summary>
    public int Count => Slots.Count;

    /// <summary>Gets a value indicating whether a slot is in the graph.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool Contains(int slot) => Slots.GetNode(slot) != HnswNodes.None;

    /// <summary>Adds the vector of a slot. If memory runs out on the way, the graph must be thrown away.</summary>
    /// <param name="slot">A slot that is not in the graph.</param>
    public void Add(int slot)
    {
        Slots.Reserve(slot);
        float[] vector = _vectors.GetVector(slot);
        if (Entry == HnswNodes.None)
        {
            Entry = Nodes.Add(NextLevel());
            Slots.Attach(slot, Entry);
            return;
        }

        int highest = Nodes.GetLevel(Entry);
        using var search = new HnswSearch(Nodes, Slots, vector, _buildCandidates);
        ReadOnlySpan<ScoredNode> found = search.FindNearest(Entry, highest, level: 0);
        int equal = FindEqual(vector, found);
        if (equal != HnswNodes.None)
        {
            Slots.Attach(slot, equal);
            return;
        }

        int level = NextLevel();
        int node = Nodes.Add(level);
        Slots.Attach(slot, node);
        _linker.Connect(node, found, level: 0);
        for (int current = 1; current <= Math.Min(level, highest); current++)
        {
            _linker.Connect(node, search.FindNearest(Entry, highest, current), current);
        }

        if (level > highest)
        {
            Entry = node;
        }
    }

    /// <summary>Takes a slot out of the graph, and closes the gap when no other slot has the same vector. Allocates nothing.</summary>
    /// <param name="slot">A slot in the graph, which still has its vector.</param>
    public void Remove(int slot)
    {
        int node = Slots.Detach(slot);
        if (Nodes.GetSlot(node) != HnswNodes.None)
        {
            return;
        }

        int level = Nodes.GetLevel(node);
        if (node == Entry)
        {
            Entry = FindNextEntry(node, level);
        }

        for (int current = level; current >= 0; current--)
        {
            _linker.Disconnect(node, current);
        }

        Nodes.Remove(node);
    }

    /// <summary>Follows a vector to another slot.</summary>
    /// <param name="from">The slot it was in, which is in the graph.</param>
    /// <param name="to">The slot it is in now, which is not.</param>
    public void Move(int from, int to) => Slots.Move(from, to);

    /// <summary>Looks for the live vector with the highest score.</summary>
    /// <param name="query">The query.</param>
    /// <param name="breadth">How many live nodes to collect.</param>
    /// <param name="expiresAtTimestamps">When each slot expires.</param>
    /// <param name="now">The current timestamp.</param>
    /// <param name="slot">The slot found.</param>
    /// <param name="raw">Its raw score.</param>
    /// <returns><see langword="false"/> when no live vector was found or too many expired ones were in the way: only a scan can then tell the best one.</returns>
    public bool TryFindBest(ReadOnlySpan<float> query, int breadth, ReadOnlySpan<long> expiresAtTimestamps, long now, out int slot, out float raw)
    {
        slot = -1;
        raw = float.NegativeInfinity;
        using var search = new HnswSearch(Nodes, Slots, query, breadth);
        int start = search.Descend(Entry, Nodes.GetLevel(Entry), end: 0);
        foreach (ScoredNode found in search.Collect(start, level: 0, expiresAtTimestamps, now))
        {
            if (-found.Score > raw)
            {
                raw = -found.Score;
                slot = Slots.FindFirstLive(found.Node, expiresAtTimestamps, now);
            }
        }

        return slot >= 0;
    }

    /// <summary>Finds a node with exactly this vector. Near is not enough: the slots of a node all report the same score.</summary>
    private int FindEqual(float[] vector, ReadOnlySpan<ScoredNode> found)
    {
        foreach (ScoredNode near in found)
        {
            if (near.Score < 1f - InMemoryConstants.Scoring.NearIdenticalTolerance)
            {
                break;
            }

            if (vector.AsSpan().SequenceEqual(Nodes.GetVector(near.Node)))
            {
                return near.Node;
            }
        }

        return HnswNodes.None;
    }

    /// <summary>A neighbour on the highest level where the node has one. Levels are connected, so where it has none it was alone.</summary>
    private int FindNextEntry(int node, int level)
    {
        for (int current = level; current >= 0; current--)
        {
            ReadOnlySpan<int> links = Nodes.GetLinks(node, current);
            if (!links.IsEmpty)
            {
                return links[0];
            }
        }

        return HnswNodes.None;
    }

    /// <summary>Draws a level: each is <c>MaxLinks</c> times less likely than the one below. Xorshift from a fixed seed, so the same changes always build the same graph.</summary>
    private int NextLevel()
    {
        _randomState ^= _randomState << 13;
        _randomState ^= _randomState >> 17;
        _randomState ^= _randomState << 5;
        return (int)(-Math.Log(_randomState / (uint.MaxValue + 1.0)) * _levelFactor);
    }
}
