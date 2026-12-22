using System.Diagnostics.CodeAnalysis;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;

namespace Semdis.InMemory.Tests;

/// <summary>What the two-step index holds, counts, allocates and lets go of.</summary>
public sealed class TwoStepIndexMemoryTests
{
    private const int Dimensions = 384;
    private const int MinEntries = 256;
    private const int RowsPerBlock = InMemoryConstants.TwoStepIndex.MaxRowsPerBlock;

    public TwoStepIndexMemoryTests() =>
        Assert.SkipUnless(TwoStepVectorIndexFactory.IsHardwareSupported, "This processor always uses the flat scan.");

    [Theory]
    [InlineData(256, 128)]
    [InlineData(257, 129)]
    public void Compressed_Copies_Start_At_The_Minimum_And_End_Below_Half_Of_It(int minEntries, int smallestKept)
    {
        TwoStepVectorIndex index = Filled(minEntries - 1, minEntries: minEntries);
        Assert.Equal(0, index.CompressedBlockCount);

        index.Add(Vector(0));
        Assert.NotEqual(0, index.CompressedBlockCount);

        RemoveDownTo(index, smallestKept);
        Assert.NotEqual(0, index.CompressedBlockCount);

        index.RemoveAt(0);
        Assert.Equal(0, index.CompressedBlockCount);
    }

    [Fact]
    public void Removing_Entries_Releases_The_Blocks_They_Filled()
    {
        TwoStepVectorIndex index = Filled(10 * RowsPerBlock);

        RemoveDownTo(index, 6 * RowsPerBlock);

        Assert.Equal(6, index.CompressedBlockCount);
    }

    [Fact]
    public void A_Scope_That_Shrinks_A_Lot_Gives_Back_Its_Block_List()
    {
        TwoStepVectorIndex index = Filled(200 * RowsPerBlock, 192);
        Assert.InRange(index.CompressedBlockCapacity, 200, 400);

        RemoveDownTo(index, 2 * RowsPerBlock);

        Assert.InRange(index.CompressedBlockCapacity, 2, InMemoryConstants.TwoStepIndex.SmallBlockList);
    }

    [Theory]
    [InlineData(1000, 1413)]
    [InlineData(long.MaxValue, long.MaxValue)] // a wrapped sum would be negative and pass every byte limit
    public void The_Index_Memory_Is_Added_Without_Overflow(long entry, long expected)
    {
        var estimator = new IndexAwareSizeEstimator(new FixedSizeEstimator(entry), new TwoStepVectorIndexFactory());

        Assert.Equal(expected, estimator.Estimate("question", "question", "answer", Dimensions, [], hasExpiry: false));
    }

    [Theory]
    [InlineData(384)]
    [InlineData(1000)] // the rest is padded
    [InlineData(1536)]
    [InlineData(3072)] // half as many rows per block
    public void The_Estimate_Covers_What_The_Copies_Allocate(int dimensions)
    {
        const int count = 32 * RowsPerBlock;
        float[] vector = Vector(1, dimensions);
        var factory = new TwoStepVectorIndexFactory();
        long flat = AllocatedByAdding(new FlatVectorIndexFactory().Create(dimensions), vector, count);

        long copies = AllocatedByAdding(factory.Create(dimensions), vector, count) - flat;

        long estimate = count * factory.EstimateBytesPerVector(dimensions);
        Assert.InRange(copies, estimate * 0.99, estimate * 1.02); // the counter includes space lost between allocation buffers
    }

    [Theory]
    [InlineData(384)]
    [InlineData(5000)] // too long for the stack, so a pooled buffer is used
    public void A_Lookup_Allocates_Nothing(int dimensions)
    {
        TwoStepVectorIndex index = Filled(MinEntries, dimensions);
        float[] query = Vector(3, dimensions);
        long[] expiresAt = new long[MinEntries];
        Array.Fill(expiresAt, long.MaxValue);
        index.TryFindBest(query, 1f, 0.9f, expiresAt, 0, out _);

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool found = index.TryFindBest(query, 1f, 0.9f, expiresAt, 0, out _);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(found);
        Assert.Equal(0, allocated);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SuppressMessage("Critical Code Smell", "S1215:GC.Collect should not be called", Justification = "Reachability after a collection is what this test checks.")]
    public void Removed_Vectors_Can_Be_Collected(bool clear)
    {
        var index = (TwoStepVectorIndex)new TwoStepVectorIndexFactory().Create(Dimensions);
        WeakReference[] vectors = AddThenRemove(index, clear);

        GC.Collect();

        Assert.DoesNotContain(vectors, vector => vector.IsAlive);
        Assert.Equal(0, index.Count);
        Assert.Equal(0, index.CompressedBlockCount);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] AddThenRemove(TwoStepVectorIndex index, bool clear)
    {
        var vectors = new WeakReference[MinEntries];
        for (int i = 0; i < vectors.Length; i++)
        {
            float[] vector = Vector(i);
            vectors[i] = new WeakReference(vector);
            index.Add(vector);
        }

        if (clear)
        {
            index.Clear();
        }
        else
        {
            RemoveDownTo(index, 0);
        }

        return vectors;
    }

    private static TwoStepVectorIndex Filled(int count, int dimensions = Dimensions, int minEntries = MinEntries)
    {
        var index = (TwoStepVectorIndex)new TwoStepVectorIndexFactory(new TwoStepIndexOptions { MinEntries = minEntries }).Create(dimensions);
        for (int i = 0; i < count; i++)
        {
            index.Add(Vector(i, dimensions));
        }

        return index;
    }

    private static void RemoveDownTo(TwoStepVectorIndex index, int count)
    {
        while (index.Count > count)
        {
            index.RemoveAt(0);
        }
    }

    private static long AllocatedByAdding(IVectorIndex index, float[] vector, int count)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; i++)
        {
            index.Add(vector);
        }

        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static float[] Vector(int seed, int dimensions = Dimensions)
    {
        var random = new Random(seed);
        float[] vector = [.. Enumerable.Range(0, dimensions).Select(_ => random.NextSingle() - 0.5f)];
        TensorPrimitives.Divide(vector, TensorPrimitives.Norm(vector), vector);
        return vector;
    }

    private sealed class FixedSizeEstimator(long bytes) : ISizeEstimator
    {
        public long Estimate(string question, string canonicalKey, string response, int dimensions, string[] tags, bool hasExpiry) => bytes;
    }
}
