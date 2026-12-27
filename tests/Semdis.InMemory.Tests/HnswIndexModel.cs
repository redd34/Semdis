using System.Numerics.Tensors;

namespace Semdis.InMemory.Tests;

/// <summary>An HNSW index beside a flat one that sees the same changes, with the expiry timestamps a partition would keep.</summary>
internal sealed class HnswIndexModel(int dimensions, HnswIndexOptions options)
{
    public const long Now = 1000;

    private readonly IVectorIndex _flat = new FlatVectorIndexFactory().Create(dimensions);
    private readonly HnswLayout _layout = new(options.MaxLinks);
    private readonly List<float[]> _vectors = [];
    private readonly List<long> _expiresAt = [];
    private int _mostVectors;

    /// <summary>Not through the factory, so a test can start the graph at the first vector.</summary>
    public HnswVectorIndex Hnsw { get; } = new(dimensions, options);

    public int Count => _vectors.Count;

    public void Add(float[] vector, bool expired = false)
    {
        Assert.Equal(_flat.Add(vector), Hnsw.Add(vector));
        _vectors.Add(vector);
        _expiresAt.Add(ExpiresAt(expired));
        _mostVectors = Math.Max(_mostVectors, Count);
    }

    public void Replace(int slot, float[] vector, bool expired = false)
    {
        _flat.Replace(slot, vector);
        Hnsw.Replace(slot, vector);
        _vectors[slot] = vector;
        _expiresAt[slot] = ExpiresAt(expired);
    }

    public void RemoveAt(int slot)
    {
        Assert.Equal(_flat.RemoveAt(slot), Hnsw.RemoveAt(slot));
        _vectors[slot] = _vectors[^1];
        _expiresAt[slot] = _expiresAt[^1];
        _vectors.RemoveAt(Count - 1);
        _expiresAt.RemoveAt(_expiresAt.Count - 1);
    }

    public void Clear()
    {
        _flat.Clear();
        Hnsw.Clear();
        _vectors.Clear();
        _expiresAt.Clear();
        _mostVectors = 0;
    }

    /// <summary>
    /// Looks up with both indexes. Whatever the graph returns must be a live slot with the exact score of its vector, never one better than the scan's.
    /// </summary>
    /// <returns>Whether the graph did as well as the scan.</returns>
    public bool FindsTheBest(float[] query, float threshold)
    {
        float norm = TensorPrimitives.Norm(query);
        long[] expiresAt = [.. _expiresAt];
        bool expectedFound = _flat.TryFindBest(query, norm, threshold, expiresAt, Now, out VectorMatch expected);
        bool found = Hnsw.TryFindBest(query, norm, threshold, expiresAt, Now, out VectorMatch actual);
        Assert.Equal(_flat.Count, Hnsw.Count);
        if (!found)
        {
            Assert.Equal(default, actual);
            return !expectedFound;
        }

        Assert.True(expectedFound);
        Assert.True(Now < expiresAt[actual.Slot], "An expired slot was returned.");
        Assert.Equal(CosineUnitScorer.Finish(CosineUnitScorer.Score(query, _vectors[actual.Slot]), norm), actual.Score);
        Assert.InRange(actual.Score, threshold, expected.Score);
        return actual.Score >= expected.Score;
    }

    /// <summary>Checks every promise the graph makes about its own structure.</summary>
    public void AssertSound()
    {
        Assert.True(Hnsw.IsGraphComplete);
        Assert.Equal(Count, Hnsw.FirstUnlinked); // or the next write walks past slots that need nothing, more of them in a larger scope
        HnswGraph graph = Hnsw.Graph!;
        HnswNodes nodes = graph.Nodes;
        int[] all = [.. Enumerable.Range(0, nodes.IdCount).Where(nodes.Exists)];

        Assert.InRange(nodes.IdCount, all.Length, _mostVectors); // ids are used again
        Assert.Equal(all, Enumerable.Range(0, Count).Select(graph.Slots.GetNode).Distinct().Order());
        long[] expiresAt = new long[Count];
        for (int slot = 0; slot < Count; slot++)
        {
            int node = graph.Slots.GetNode(slot);
            Assert.Equal(_vectors[slot], nodes.GetVector(node));
            expiresAt[slot] = Now + 1;
            Assert.Equal(slot, graph.Slots.FindFirstLive(node, expiresAt, Now));
            expiresAt[slot] = 0;
        }

        int highest = all.Max(nodes.GetLevel);
        Assert.Equal(highest, nodes.GetLevel(graph.Entry));
        for (int level = 0; level <= highest; level++)
        {
            int[] onLevel = [.. all.Where(node => nodes.GetLevel(node) >= level)];
            foreach (int node in onLevel)
            {
                int[] links = nodes.GetLinks(node, level).ToArray();
                Assert.InRange(links.Length, 0, _layout.Limit(level));
                Assert.Distinct(links);
                Assert.DoesNotContain(node, links);
                Assert.All(links, other => Assert.True(nodes.Exists(other) && nodes.GetLevel(other) >= level && nodes.AreLinked(other, node, level)));
            }

            Assert.Equal(onLevel.Length, CountReachable(nodes, graph.Entry, level));
        }
    }

    private static int CountReachable(HnswNodes nodes, int start, int level)
    {
        var reached = new HashSet<int> { start };
        var open = new Queue<int>(reached);
        while (open.TryDequeue(out int node))
        {
            foreach (int next in nodes.GetLinks(node, level))
            {
                if (reached.Add(next))
                {
                    open.Enqueue(next);
                }
            }
        }

        return reached.Count;
    }

    private static long ExpiresAt(bool expired) => expired ? Now : Now + 1;
}
