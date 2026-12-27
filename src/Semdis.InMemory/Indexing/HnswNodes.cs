using System.Diagnostics;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Indexing;

/// <summary>
/// The nodes of a graph and the links between them. A link always exists in both directions, so removing a node finds everything that points to it.
/// Node ids do not change while other nodes come and go, unlike slots, and the ids of removed nodes are used again. A node has no vector of its own:
/// it knows a slot that does, so it cannot keep a removed vector alive.
/// </summary>
internal sealed class HnswNodes(HnswLayout layout, FlatVectorIndex<CosineUnitScorer> vectors)
{
    /// <summary>No node.</summary>
    public const int None = -1;

    private int[]?[] _links = [];

    // A slot of each node, or for a removed node the next one in the chain of free ids.
    private int[] _slots = [];
    private int _used;
    private int _firstFree = None;

    /// <summary>Gets the number of nodes.</summary>
    public int Count { get; private set; }

    /// <summary>Gets the number of ids ever given out; every id is below it.</summary>
    public int IdCount => _used;

    /// <summary>Adds a node without links and without a slot.</summary>
    /// <param name="level">Its highest level.</param>
    /// <returns>The node.</returns>
    public int Add(int level)
    {
        int[] links = new int[layout.Offset(level + 1)];
        int node = _firstFree;
        if (node != None)
        {
            _firstFree = _slots[node];
        }
        else
        {
            if (_used == _slots.Length)
            {
                int capacity = Math.Max(InMemoryConstants.FlatIndex.InitialCapacity, _used * 2);
                Array.Resize(ref _links, capacity);
                Array.Resize(ref _slots, capacity);
            }

            node = _used++;
        }

        _links[node] = links;
        _slots[node] = None;
        Count++;
        return node;
    }

    /// <summary>Removes a node that has no links left.</summary>
    /// <param name="node">The node.</param>
    public void Remove(int node)
    {
        _links[node] = null;
        _slots[node] = _firstFree;
        _firstFree = node;
        Count--;
    }

    /// <summary>Gets a value indicating whether <paramref name="node"/> is in use.</summary>
    /// <param name="node">An id below <see cref="IdCount"/>.</param>
    /// <returns><see langword="false"/> for the id of a removed node.</returns>
    public bool Exists(int node) => _links[node] is not null;

    /// <summary>Gets the vector of a node.</summary>
    /// <param name="node">The node.</param>
    /// <returns>The vector.</returns>
    public float[] GetVector(int node) => vectors.GetVector(_slots[node]);

    /// <summary>Gets a slot of a node.</summary>
    /// <param name="node">The node.</param>
    /// <returns>The slot, or <see cref="None"/>.</returns>
    public int GetSlot(int node) => _slots[node];

    /// <summary>Changes the slot of a node.</summary>
    /// <param name="node">The node.</param>
    /// <param name="slot">A slot with the same vector, or <see cref="None"/>.</param>
    public void SetSlot(int node, int slot) => _slots[node] = slot;

    /// <summary>Gets the highest level of a node.</summary>
    /// <param name="node">The node.</param>
    /// <returns>The level; 0 is the lowest and holds every node.</returns>
    public int GetLevel(int node) => layout.LevelOf(_links[node]!.Length);

    /// <summary>Compares a vector with the one of a node, exactly as the flat scan does.</summary>
    /// <param name="query">The vector.</param>
    /// <param name="node">The node.</param>
    /// <returns>The raw score.</returns>
    public float Score(ReadOnlySpan<float> query, int node) => CosineUnitScorer.Score(query, GetVector(node));

    /// <summary>Gets the nodes linked to <paramref name="node"/>. The span shows later changes, so copy it before changing links.</summary>
    /// <param name="node">The node.</param>
    /// <param name="level">A level the node is on.</param>
    /// <returns>The linked nodes.</returns>
    public ReadOnlySpan<int> GetLinks(int node, int level)
    {
        Span<int> block = _links[node].AsSpan(layout.Offset(level));
        return block.Slice(1, block[0]);
    }

    /// <summary>Gets a value indicating whether two nodes are linked.</summary>
    /// <param name="first">A node.</param>
    /// <param name="second">Another node.</param>
    /// <param name="level">A level both are on.</param>
    /// <returns><see langword="true"/> when they are.</returns>
    public bool AreLinked(int first, int second, int level) => GetLinks(first, level).Contains(second);

    /// <summary>Gets a value indicating whether a node can take another link.</summary>
    /// <param name="node">The node.</param>
    /// <param name="level">A level the node is on.</param>
    /// <returns><see langword="true"/> when it can.</returns>
    public bool HasRoom(int node, int level) => GetLinks(node, level).Length < layout.Limit(level);

    /// <summary>Gets a value indicating whether a node holds one link too many, so one must go.</summary>
    /// <param name="node">The node.</param>
    /// <param name="level">A level the node is on.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool IsOverLimit(int node, int level) => GetLinks(node, level).Length > layout.Limit(level);

    /// <summary>Links two nodes that are not linked yet. Neither may be over its limit.</summary>
    /// <param name="first">A node.</param>
    /// <param name="second">Another node.</param>
    /// <param name="level">A level both are on.</param>
    public void Link(int first, int second, int level)
    {
        Append(first, second, level);
        Append(second, first, level);
    }

    /// <summary>Removes the link between two nodes.</summary>
    /// <param name="first">A node.</param>
    /// <param name="second">A node linked to it.</param>
    /// <param name="level">The level of the link.</param>
    public void Unlink(int first, int second, int level)
    {
        Take(first, second, level);
        Take(second, first, level);
    }

    private void Append(int node, int other, int level)
    {
        Span<int> block = _links[node].AsSpan(layout.Offset(level));
        block[++block[0]] = other;
    }

    private void Take(int node, int other, int level)
    {
        Span<int> block = _links[node].AsSpan(layout.Offset(level));
        int position = block.Slice(1, block[0]).IndexOf(other);
        Debug.Assert(position >= 0, "Links exist in both directions.");
        block[position + 1] = block[block[0]--];
    }
}
