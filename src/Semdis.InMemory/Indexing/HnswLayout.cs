using System.Runtime.InteropServices;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Indexing;

/// <summary>How many links the nodes of a graph may have, and where each level's links are in a node's array.</summary>
/// <param name="MaxLinks">The links a new node gets on each level, and the most it may hold on every level above the lowest.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct HnswLayout(int MaxLinks)
{
    /// <summary>Gets the memory the graph takes for one vector: its links, on the average number of levels, and its slots in the lists.</summary>
    public long BytesPerVector =>
        InMemoryConstants.SizeEstimator.ArrayHeaderBytes + InMemoryConstants.HnswIndex.ListBytes
        + (sizeof(int) * ((long)BlockLength(0) + (BlockLength(1) / (MaxLinks - 1))));

    /// <summary>Gets the most links a node may hold on <paramref name="level"/>. The lowest level has twice as many: every lookup ends there.</summary>
    /// <param name="level">The level.</param>
    /// <returns>The limit.</returns>
    public int Limit(int level) => level == 0 ? 2 * MaxLinks : MaxLinks;

    /// <summary>Gets where the links of <paramref name="level"/> start: first their number, then the links.</summary>
    /// <param name="level">The level.</param>
    /// <returns>The offset, which is also the array length of a node whose highest level is one lower.</returns>
    public int Offset(int level) => level == 0 ? 0 : BlockLength(0) + ((level - 1) * BlockLength(1));

    /// <summary>Gets the highest level of a node from the length of its array.</summary>
    /// <param name="length">The array length.</param>
    /// <returns>The level.</returns>
    public int LevelOf(int length) => (length - BlockLength(0)) / BlockLength(1);

    /// <summary>The number of links, the links, and one place more, so a link can be added before the one it replaces is chosen.</summary>
    private int BlockLength(int level) => Limit(level) + 2;
}
