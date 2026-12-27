using System.Runtime.InteropServices;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Indexing;

/// <summary>
/// Which node of a graph each slot belongs to, and back. Slots with equal vectors share one node: as nodes of their own they would crowd out every other
/// node around them, and a lookup that comes across one of many copies would have to walk through them all.
/// </summary>
internal sealed class HnswSlots(HnswNodes nodes)
{
    /// <summary>No slot, or no node.</summary>
    private const int None = HnswNodes.None;

    // The slots of one node are a list that starts at the slot the node knows. Slots past the end of the array have no node.
    private Membership[] _members = [];

    /// <summary>Gets the number of slots that have a node.</summary>
    public int Count { get; private set; }

    /// <summary>Gets the node of a slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The node, or <see cref="HnswNodes.None"/>.</returns>
    public int GetNode(int slot) => slot < _members.Length ? _members[slot].Node : None;

    /// <summary>Makes room for a slot, so <see cref="Attach"/> does not allocate.</summary>
    /// <param name="slot">The slot.</param>
    public void Reserve(int slot)
    {
        int length = _members.Length;
        if (slot >= length)
        {
            Array.Resize(ref _members, Math.Max(Math.Max(InMemoryConstants.FlatIndex.InitialCapacity, slot + 1), length * 2));
            _members.AsSpan(length).Fill(new Membership(None, None, None));
        }
    }

    /// <summary>Gives a slot to a node.</summary>
    /// <param name="slot">A slot without a node, for which there is room.</param>
    /// <param name="node">The node.</param>
    public void Attach(int slot, int node)
    {
        Put(slot, new Membership(node, None, nodes.GetSlot(node)));
        Count++;
    }

    /// <summary>Takes a slot from its node.</summary>
    /// <param name="slot">A slot with a node.</param>
    /// <returns>The node. Its slot is <see cref="HnswNodes.None"/> when this was the last one.</returns>
    public int Detach(int slot)
    {
        Membership member = _members[slot];
        _members[slot] = new Membership(None, None, None);
        Count--;
        if (member.Previous == None)
        {
            nodes.SetSlot(member.Node, member.Next);
        }
        else
        {
            _members[member.Previous].Next = member.Next;
        }

        if (member.Next != None)
        {
            _members[member.Next].Previous = member.Previous;
        }

        return member.Node;
    }

    /// <summary>Follows a vector to another slot.</summary>
    /// <param name="from">The slot the vector was in, which has a node.</param>
    /// <param name="to">The slot it is in now, which has none.</param>
    public void Move(int from, int to)
    {
        Put(to, _members[from]);
        _members[from] = new Membership(None, None, None);
    }

    /// <summary>Finds the first slot of a node that has not expired.</summary>
    /// <param name="node">The node.</param>
    /// <param name="expiresAtTimestamps">When each slot expires; empty when no slot counts as expired.</param>
    /// <param name="now">The current timestamp.</param>
    /// <returns>The slot, or -1 when they all have expired.</returns>
    public int FindFirstLive(int node, ReadOnlySpan<long> expiresAtTimestamps, long now)
    {
        int first = None;
        for (int slot = nodes.GetSlot(node); slot != None; slot = _members[slot].Next)
        {
            if ((first == None || slot < first) && (expiresAtTimestamps.IsEmpty || now < expiresAtTimestamps[slot]))
            {
                first = slot;
            }
        }

        return first;
    }

    /// <summary>Writes a slot into the list of its node, between the two it names.</summary>
    private void Put(int slot, Membership member)
    {
        _members[slot] = member;
        if (member.Previous == None)
        {
            nodes.SetSlot(member.Node, slot);
        }
        else
        {
            _members[member.Previous].Next = slot;
        }

        if (member.Next != None)
        {
            _members[member.Next].Previous = slot;
        }
    }

    /// <summary>The node of a slot and the slots before and after it in the node's list. An automatic layout would round its 12 bytes up to 16.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private record struct Membership(int Node, int Previous, int Next);
}
