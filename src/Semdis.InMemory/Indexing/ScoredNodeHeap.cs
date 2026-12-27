using System.Buffers;

namespace Semdis.InMemory.Indexing;

/// <summary>A binary heap of nodes in a pooled array, with the highest score on top. Store negated scores to have the lowest on top.</summary>
internal ref struct ScoredNodeHeap(int capacity) : IDisposable
{
    private ScoredNode[] _items = ArrayPool<ScoredNode>.Shared.Rent(capacity);

    /// <summary>Gets the number of nodes held.</summary>
    public int Count { get; private set; }

    /// <summary>Gets the node with the highest score. The heap must not be empty.</summary>
    public readonly ScoredNode Top => _items[0];

    /// <summary>Gets the nodes held, in no useful order.</summary>
    public readonly Span<ScoredNode> Items => _items.AsSpan(0, Count);

    /// <summary>Removes every node.</summary>
    public void Clear() => Count = 0;

    /// <summary>Adds a node.</summary>
    /// <param name="item">The node.</param>
    public void Push(ScoredNode item)
    {
        if (Count == _items.Length)
        {
            Grow();
        }

        int position = Count++;
        while (position > 0)
        {
            int parent = (position - 1) / 2;
            if (_items[parent].Score >= item.Score)
            {
                break;
            }

            _items[position] = _items[parent];
            position = parent;
        }

        _items[position] = item;
    }

    /// <summary>Removes the node on top. The heap must not be empty.</summary>
    /// <returns>The node.</returns>
    public ScoredNode Pop()
    {
        ScoredNode top = _items[0];
        ScoredNode last = _items[--Count];
        int position = 0;
        while (BestChild(position) is var child && child < Count && _items[child].Score > last.Score)
        {
            _items[position] = _items[child];
            position = child;
        }

        _items[position] = last;
        return top;
    }

    /// <summary>Gives the array back to the pool.</summary>
    public readonly void Dispose() => ArrayPool<ScoredNode>.Shared.Return(_items);

    private readonly int BestChild(int parent)
    {
        int left = (2 * parent) + 1;
        return left + 1 < Count && _items[left + 1].Score > _items[left].Score ? left + 1 : left;
    }

    private void Grow()
    {
        ScoredNode[] larger = ArrayPool<ScoredNode>.Shared.Rent(2 * _items.Length);
        _items.CopyTo(larger, 0);
        ArrayPool<ScoredNode>.Shared.Return(_items);
        _items = larger;
    }
}
