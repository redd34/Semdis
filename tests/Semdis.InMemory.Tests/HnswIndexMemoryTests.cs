using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using static Semdis.InMemory.Tests.UnitVectors;

namespace Semdis.InMemory.Tests;

/// <summary>What the HNSW index counts, allocates and lets go of.</summary>
public sealed class HnswIndexMemoryTests
{
    private const int Dimensions = 32;
    private const int Count = 1024;

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    public void The_Estimate_Covers_What_The_Graph_Allocates(int maxLinks)
    {
        var options = new HnswIndexOptions { MinEntries = 128, MaxLinks = maxLinks, BuildCandidates = 32 };
        var index = new HnswVectorIndex(Dimensions, options);
        Fill(index, Vectors());
        HnswNodes filled = index.Graph!.Nodes;
        int[] levels = [.. Enumerable.Range(0, Count).Select(filled.GetLevel)];

        // Only the graph's own storage: searching for the links also rents pooled arrays, which are not part of any entry.
        long before = GC.GetAllocatedBytesForCurrentThread();
        var nodes = new HnswNodes(new HnswLayout(maxLinks), new FlatVectorIndex<CosineUnitScorer>(Dimensions));
        var slots = new HnswSlots(nodes);
        for (int slot = 0; slot < Count; slot++)
        {
            slots.Reserve(slot);
            slots.Attach(slot, nodes.Add(levels[slot]));
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        long estimate = Count * new HnswVectorIndexFactory(options).EstimateBytesPerVector(Dimensions);
        Assert.InRange(allocated, estimate * 0.95, estimate * 1.05); // the number of links depends on the levels drawn
    }

    [Theory]
    [InlineData(2 * Count, false)]
    [InlineData(12 * Count, true)] // the walk meets so many nodes before it gives up that the first buffer is too small
    public void A_Lookup_Allocates_Nothing(int count, bool mostExpired)
    {
        HnswVectorIndex index = CreateFilled(count);
        float[] query = Noise(new Random(3), Dimensions);
        long[] expiresAt = new long[index.Count];
        Array.Fill(expiresAt, mostExpired ? 0 : long.MaxValue);
        expiresAt[7] = long.MaxValue;
        bool found = false;

        long allocated = LeastAllocatedBy(() => found = index.TryFindBest(query, 1f, -1f, expiresAt, 0, out _));

        Assert.True(found);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void A_Removal_Allocates_Nothing()
    {
        HnswVectorIndex index = CreateFilled(2 * Count);

        long allocated = LeastAllocatedBy(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                index.RemoveAt(i);
            }
        });

        Assert.Equal(0, allocated);
    }

    [Theory]
    [InlineData("clear")]
    [InlineData("remove all")]
    [InlineData("remove all but one")] // the graph stays, and only its own references are gone
    [SuppressMessage("Critical Code Smell", "S1215:GC.Collect should not be called", Justification = "Reachability after a collection is what this test checks.")]
    public void Removed_Vectors_Can_Be_Collected(string how)
    {
        var index = new HnswVectorIndex(Dimensions, new HnswIndexOptions { MinEntries = 1 });
        WeakReference[] vectors = AddThenRemove(index, how);

        GC.Collect();

        Assert.Equal(index.Count, vectors.Count(vector => vector.IsAlive));
        Assert.Equal(index.Count == 0, index.Graph is null);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] AddThenRemove(HnswVectorIndex index, string how)
    {
        float[][] vectors = Vectors();
        Fill(index, vectors);
        if (how == "clear")
        {
            index.Clear();
        }

        while (index.Count > (how == "remove all but one" ? 1 : 0))
        {
            index.RemoveAt(index.Count / 2);
        }

        return [.. vectors.Select(vector => new WeakReference(vector))];
    }

    private static HnswVectorIndex CreateFilled(int count)
    {
        var index = new HnswVectorIndex(Dimensions, new HnswIndexOptions { MinEntries = 128, BuildCandidates = 16 });
        Fill(index, Vectors(count));
        Assert.True(index.IsGraphComplete);
        return index;
    }

    /// <summary>
    /// The least of several runs. A garbage collection, which any other test can cause, may empty the shared array pool, and the next run then fills
    /// it again. What the code itself allocates is in every run.
    /// </summary>
    private static long LeastAllocatedBy(Action action)
    {
        long least = long.MaxValue;
        for (int run = 0; run < 5; run++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return least;
    }

    private static void Fill(HnswVectorIndex index, float[][] vectors)
    {
        foreach (float[] vector in vectors)
        {
            index.Add(vector);
        }
    }

    private static float[][] Vectors(int count = Count)
    {
        var random = new Random(5);
        return [.. Enumerable.Range(0, count).Select(_ => Noise(random, Dimensions))];
    }
}
