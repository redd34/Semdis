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
        float[][] vectors = Vectors();
        Fill(new HnswVectorIndexFactory(options).Create(Dimensions), vectors); // fills the array pools
        long flat = AllocatedByAdding(new FlatVectorIndexFactory(), vectors);

        long graph = AllocatedByAdding(new HnswVectorIndexFactory(options), vectors) - flat;

        long estimate = Count * new HnswVectorIndexFactory(options).EstimateBytesPerVector(Dimensions);
        Assert.InRange(graph, estimate * 0.9, estimate * 1.1); // the number of links depends on the levels drawn
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // so many nodes to walk through that the first buffer is too small
    public void A_Lookup_Allocates_Nothing(bool mostExpired)
    {
        HnswVectorIndex index = CreateFilled();
        float[] query = Noise(new Random(3), Dimensions);
        long[] expiresAt = new long[index.Count];
        Array.Fill(expiresAt, mostExpired ? 0 : long.MaxValue);
        expiresAt[7] = long.MaxValue;
        index.TryFindBest(query, 1f, -1f, expiresAt, 0, out _);

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool found = index.TryFindBest(query, 1f, -1f, expiresAt, 0, out _);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(found);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void A_Removal_Allocates_Nothing()
    {
        HnswVectorIndex index = CreateFilled();
        index.RemoveAt(0);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            index.RemoveAt(i);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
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

    private static HnswVectorIndex CreateFilled()
    {
        var index = new HnswVectorIndex(Dimensions, new HnswIndexOptions { MinEntries = 128 });
        Fill(index, Vectors(2 * Count));
        Assert.True(index.IsGraphComplete);
        return index;
    }

    private static long AllocatedByAdding(IVectorIndexFactory factory, float[][] vectors)
    {
        IVectorIndex index = factory.Create(Dimensions);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Fill(index, vectors);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static void Fill(IVectorIndex index, float[][] vectors)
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
