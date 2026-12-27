using Microsoft.Extensions.Time.Testing;
using static Semdis.InMemory.Tests.UnitVectors;

namespace Semdis.InMemory.Tests;

/// <summary>
/// The promises of the HNSW index: a sound graph after every kind of change, live slots with exact scores, and nearly always the best one.
/// The levels come from a fixed seed, so every run builds the same graphs.
/// </summary>
public sealed class HnswIndexTests
{
    private const int Dimensions = 32;

    [Theory]
    [InlineData(4, 0.3f)] // few links, tight topics: links run out all the time
    [InlineData(4, 3f)] // hardly any two neighbours are linked, so links must be handed on
    [InlineData(16, 0.3f)]
    [InlineData(32, 1f)] // the largest repair
    public void The_Graph_Stays_Sound_Through_Every_Kind_Of_Change(int maxLinks, float distance)
    {
        var random = new Random(maxLinks);
        var model = new HnswIndexModel(Dimensions, new HnswIndexOptions { MinEntries = 1, MaxLinks = maxLinks });
        float[][] topics = Topics(random, 10);
        int lookups = 0;
        int best = 0;
        foreach ((int steps, int addPercent, int removePercent) in new[] { (900, 90, 5), (900, 33, 33), (700, 5, 90), (600, 80, 10) })
        {
            for (int step = 0; step < steps; step++)
            {
                float[] vector = Near(random, topics[random.Next(topics.Length)], distance);
                int choice = random.Next(100);
                bool expired = random.Next(5) == 0;
                if (model.Count < 2 || choice < addPercent)
                {
                    model.Add(vector, expired);
                }
                else if (choice < addPercent + removePercent)
                {
                    model.RemoveAt(random.Next(model.Count));
                }
                else
                {
                    model.Replace(random.Next(model.Count), vector, expired);
                }

                lookups++;
                best += model.FindsTheBest(Scaled(Near(random, vector, 0.2f), 3f), 0.5f) ? 1 : 0;
            }

            model.AssertSound();
        }

        Assert.InRange(best, lookups * 0.98, lookups);
        model.Clear();
        Assert.True(model.FindsTheBest(topics[0], 0.01f));
        model.Add(topics[0]);
        model.AssertSound();
    }

    [Fact]
    public void Every_Vector_Is_Still_Found_After_The_Scope_Was_Replaced_Many_Times()
    {
        const int count = 1000;
        var random = new Random(8);
        var model = new HnswIndexModel(Dimensions, new HnswIndexOptions { MinEntries = 128 });
        float[][] topics = Topics(random, 25);
        float[] Next() => Near(random, topics[random.Next(topics.Length)], 0.6f);
        for (int i = 0; i < count; i++)
        {
            model.Add(Next());
        }

        // The oldest entry goes, as in a full cache. Slot 0 is the oldest only once, so this also moves entries around.
        for (int i = 0; i < 8 * count; i++)
        {
            model.RemoveAt(i * 7 % count);
            model.Add(Next());
        }

        model.AssertSound();
        int best = Enumerable.Range(0, 1000).Count(_ => model.FindsTheBest(Next(), 0.01f));
        Assert.InRange(best, 990, 1000);
    }

    [Fact]
    public void Removing_The_Entry_Point_Again_And_Again_Leaves_A_Sound_Graph()
    {
        var random = new Random(4);
        var model = new HnswIndexModel(Dimensions, new HnswIndexOptions { MinEntries = 1, MaxLinks = 4 });
        for (int i = 0; i < 300; i++)
        {
            model.Add(Noise(random, Dimensions));
        }

        while (model.Count > 1)
        {
            HnswGraph graph = model.Hnsw.Graph!;
            model.RemoveAt(graph.Nodes.GetSlot(graph.Entry));
            model.AssertSound();
        }

        model.RemoveAt(0);
        Assert.True(model.FindsTheBest(Noise(random, Dimensions), 0.01f));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Many_Copies_Of_One_Vector_Do_Not_Hide_The_Others(bool mixed)
    {
        var random = new Random(6);
        var model = new HnswIndexModel(Dimensions, new HnswIndexOptions { MinEntries = 1 });
        float[] copied = Noise(random, Dimensions);
        float[][] others = [.. Enumerable.Range(0, 500).Select(i => i % 2 == 0 ? Near(random, copied, 0.5f) : Noise(random, Dimensions))];
        float[][] all = [.. Enumerable.Range(0, 1000).Select(_ => copied.ToArray()), .. others]; // far more copies than a lookup collects
        if (mixed)
        {
            random.Shuffle(all);
        }

        foreach (float[] vector in all)
        {
            model.Add(vector);
        }

        model.AssertSound();
        Assert.True(model.FindsTheBest(copied, 1f));
        Assert.Equal(others.Length, others.Count(other => model.FindsTheBest(other, 0.99f)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // every expired vector is the same one, a perfect match
    public void A_Live_Match_Behind_Expired_Neighbours_Is_Found(bool copies)
    {
        var random = new Random(12);
        var model = new HnswIndexModel(Dimensions, new HnswIndexOptions { MinEntries = 1, SearchCandidates = 10 });
        float[] query = Noise(random, Dimensions);
        float[] live = Near(random, query, 0.5f);
        float distance = copies ? 0f : 0.2f;
        for (int i = 0; i < 1500; i++)
        {
            bool near = i % 3 != 0;
            model.Add(near ? Near(random, query, distance) : Noise(random, Dimensions), expired: near);
            if (i == 700)
            {
                model.Add(live);
            }
        }

        Assert.True(model.FindsTheBest(query, 0.8f));
    }

    /// <summary>A walk through every expired vector would take several times as long as the scan.</summary>
    [Theory]
    [InlineData(150, true)]
    [InlineData(500, false)]
    public void A_Lookup_Walks_Past_Some_Expired_Neighbours_And_Scans_When_There_Are_Too_Many(int expired, bool walks)
    {
        var random = new Random(14);
        var model = new HnswIndexModel(Dimensions, new HnswIndexOptions { MinEntries = 1, SearchCandidates = 10 });
        float[] query = Noise(random, Dimensions);
        long[] expiresAt = new long[1500];
        for (int i = 0; i < expiresAt.Length; i++)
        {
            bool near = i < expired;
            model.Add(near ? Near(random, query, 0.2f) : Noise(random, Dimensions), near);
            expiresAt[i] = near ? HnswIndexModel.Now : long.MaxValue;
        }

        model.Replace(700, Near(random, query, 0.5f)); // farther away than all the expired ones

        Assert.Equal(walks, model.Hnsw.Graph!.TryFindBest(query, breadth: 10, expiresAt, HnswIndexModel.Now, out int slot, out _));
        Assert.Equal(walks ? 700 : -1, slot);
        Assert.True(model.FindsTheBest(query, 0.8f));
    }

    [Fact]
    public void A_Scope_Where_Everything_Expired_Has_No_Match()
    {
        var random = new Random(13);
        var model = new HnswIndexModel(Dimensions, new HnswIndexOptions { MinEntries = 1 });
        for (int i = 0; i < 300; i++)
        {
            model.Add(Noise(random, Dimensions), expired: true);
        }

        Assert.True(model.FindsTheBest(Noise(random, Dimensions), -1f));
    }

    [Fact]
    public void Equal_Scores_Give_The_First_Live_Slot()
    {
        var random = new Random(3);
        var model = new HnswIndexModel(Dimensions, new HnswIndexOptions { MinEntries = 1 });
        float[] tied = Noise(random, Dimensions);
        for (int i = 0; i < 200; i++)
        {
            model.Add(i % 10 == 5 ? tied : Noise(random, Dimensions), expired: i < 20);
        }

        long[] expiresAt = [.. Enumerable.Range(0, 200).Select(i => i < 20 ? 0 : long.MaxValue)];
        Assert.True(model.Hnsw.TryFindBest(tied, 1f, 1f, expiresAt, now: 1, out VectorMatch best));
        Assert.Equal(new VectorMatch(25, 1f), best); // 5 and 15 are expired
    }

    /// <summary>
    /// No write links more than a few vectors, whatever happens to the scope while the graph is behind, and lookups stay exact until it is complete.
    /// </summary>
    [Fact]
    public void The_Graph_Is_Built_By_Many_Writes_And_Dropped_Below_Half_The_Minimum()
    {
        const int minEntries = 200;
        var random = new Random(21);
        var model = new HnswIndexModel(Dimensions, new HnswIndexOptions { MinEntries = minEntries });
        while (model.Count < minEntries - 1)
        {
            model.Add(Noise(random, Dimensions));
        }

        Assert.Null(model.Hnsw.Graph);
        int writes = 0;
        while (!model.Hnsw.IsGraphComplete)
        {
            int before = model.Hnsw.Graph?.Count ?? 0;
            switch (writes++ % 5)
            {
                case 0:
                    model.RemoveAt(random.Next(model.Count)); // often moves a vector that is not linked yet to the front
                    break;
                case 1:
                    model.Replace(random.Next(model.Count), Noise(random, Dimensions));
                    break;
                default:
                    model.Add(Noise(random, Dimensions));
                    break;
            }

            Assert.InRange(model.Hnsw.Graph?.Count ?? 0, before - 1, before + InMemoryConstants.HnswIndex.LinkedPerWrite);
            Assert.True(model.FindsTheBest(Noise(random, Dimensions), 0.01f));
            Assert.InRange(writes, 1, minEntries);
        }

        model.AssertSound();
        while (model.Count > minEntries / 2)
        {
            model.RemoveAt(random.Next(model.Count));
        }

        model.AssertSound();
        model.RemoveAt(0);
        Assert.Null(model.Hnsw.Graph);
    }

    [Fact]
    public void Invalid_Calls_Are_Rejected_And_Change_Nothing()
    {
        var random = new Random(3);
        var model = new HnswIndexModel(Dimensions, new HnswIndexOptions { MinEntries = 1 });
        for (int i = 0; i < 100; i++)
        {
            model.Add(Noise(random, Dimensions));
        }

        float[] valid = Noise(random, Dimensions);
        Assert.Throws<ArgumentException>(() => model.Hnsw.Add(valid[..8]));
        Assert.Throws<ArgumentException>(() => model.Hnsw.Replace(0, valid[..8]));
        Assert.Throws<ArgumentException>(() => model.Hnsw.TryFindBest(valid.AsSpan(1), 1f, 1f, new long[100], 0, out _));
        foreach (int slot in new[] { -1, 100 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => model.Hnsw.Replace(slot, valid));
            Assert.Throws<ArgumentOutOfRangeException>(() => model.Hnsw.RemoveAt(slot));
        }

        model.AssertSound();
    }

    /// <summary>Two whole stores, one per index, see the same writes, removals, expiry and eviction. The data is easy enough that the graph misses nothing.</summary>
    [Fact]
    public void A_Store_Answers_Like_One_With_The_Flat_Index()
    {
        var random = new Random(11);
        var time = new FakeTimeProvider();
        var options = new InMemoryStoreOptions { SimilarityThreshold = 0.8f, MaxEntries = 400, TimeProvider = time };
        InMemoryStore flat = new(options);
        InMemoryStore hnsw = new(options, new InMemoryStoreComponents { VectorIndexFactory = new HnswVectorIndexFactory(new HnswIndexOptions { MinEntries = 128 }) });
        CacheScope scope = TestData.Scope(dimensions: Dimensions);
        float[][] topics = Topics(random, 8);
        for (int step = 0; step < 3000; step++)
        {
            int topic = random.Next(topics.Length);
            float[] vector = Near(random, topics[topic], 0.5f);
            string question = "question " + random.Next(700);
            var entry = new CacheEntryOptions { Tags = ["topic-" + topic], TimeToLive = TimeSpan.FromSeconds(random.Next(1, 3000)) };
            flat.Store(scope, question, TestData.Answer("a" + step), vector, entry);
            hnsw.Store(scope, question, TestData.Answer("a" + step), vector, entry);
            if (step % 250 == 249)
            {
                Assert.Equal(flat.RemoveByTag(scope, "topic-" + topic), hnsw.RemoveByTag(scope, "topic-" + topic));
            }

            time.Advance(TimeSpan.FromSeconds(1));
            float[] query = Near(random, topics[random.Next(topics.Length)], 0.4f);
            CacheLookupResult expected = flat.FindSimilar(scope, query);
            CacheLookupResult actual = hnsw.FindSimilar(scope, query);
            Assert.Equal((expected.IsHit, expected.Similarity, expected.Entry?.Response.Text), (actual.IsHit, actual.Similarity, actual.Entry?.Response.Text));
        }

        hnsw.ValidateInvariants();
    }

    private static float[][] Topics(Random random, int count) => [.. Enumerable.Range(0, count).Select(_ => Noise(random, Dimensions))];
}
