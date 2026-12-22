using System.Numerics.Tensors;
using Microsoft.Extensions.Time.Testing;

namespace Semdis.InMemory.Tests;

/// <summary>The promise of the two-step index: the same slot and the same score as the flat index, to the last bit, whatever happens to the scope.</summary>
public sealed class TwoStepIndexEquivalenceTests
{
    private const int MinEntries = 128;
    private const long Now = 1000;
    private static readonly float[] s_thresholds = [0.01f, 0.3f, 0.5f, 0.8f, 0.9f, 0.95f, 0.999995f, 1f];

    [Theory]
    [InlineData(192)]
    [InlineData(200)] // the rest needs padding
    [InlineData(384)]
    [InlineData(1536)]
    [InlineData(3072)] // blocks of 32
    public void Every_Change_And_Lookup_Gives_The_Flat_Result(int dimensions)
    {
        var random = new Random(dimensions);
        var pair = new IndexPair(dimensions);
        float[][] topics = [.. Enumerable.Range(0, 6).Select(_ => Noise(random, dimensions))];

        // Grows past the minimum, shrinks below half of it and grows again, so both switches happen under test.
        foreach ((int steps, int addPercent) in new[] { (350, 90), (450, 10), (350, 90) })
        {
            for (int step = 0; step < steps; step++)
            {
                pair.Change(random, addPercent, topics);
                float[] query = Scaled(Near(random, topics[random.Next(topics.Length)], random.NextSingle()), MathF.Pow(10f, random.Next(-3, 4)));
                pair.AssertSameResult(query, s_thresholds[step % s_thresholds.Length]);
            }
        }

        pair.Clear();
        pair.AssertSameResult(topics[0], 0.01f);
    }

    [Theory]
    [InlineData(1.2e-19f)]
    [InlineData(1e17f)]
    public void Extreme_Query_Lengths_Give_The_Flat_Result(float length)
    {
        const int dimensions = 384;
        var random = new Random(7);
        var pair = new IndexPair(dimensions);
        float[] topic = Noise(random, dimensions);
        for (int i = 0; i < 2 * MinEntries; i++)
        {
            pair.Add(Near(random, topic, 0.3f));
        }

        for (int i = 0; i < 50; i++)
        {
            float[] query = Near(random, topic, 0.3f);
            pair.AssertSameResult(Scaled(query, length), 0.8f, mustHit: true);
        }
    }

    // The store rejects such queries, but the index can be called directly. Scaling their values to bytes would overflow or divide by zero.
    [Theory]
    [InlineData(1e-37f)]
    [InlineData(float.Epsilon)]
    public void A_Query_Too_Short_To_Compress_Gives_The_Flat_Result(float value)
    {
        const int dimensions = 192;
        var pair = new IndexPair(dimensions);
        float[] axis = new float[dimensions];
        axis[0] = 1f;
        for (int i = 0; i < MinEntries; i++)
        {
            pair.Add(axis);
        }

        float[] query = new float[dimensions];
        query[0] = value;
        pair.AssertSameResult(query, 1f, queryNorm: value, mustHit: true);
    }

    // The rounding margin assumes lengths of 1. Here either the query or the stored vectors are 127 times longer than claimed, so the rounding
    // errors are too, and the two best vectors are closer together than that. Trusting the lengths can skip the better one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Wrong_Lengths_Give_The_Flat_Result(bool longQuery)
    {
        const int dimensions = 16_384;
        float[] best = [.. Enumerable.Repeat(126f / 127f, dimensions - 1), 1f];
        float[] close = [.. best];
        close[0] -= 1f / 64;
        float[] opposite = new float[dimensions];
        opposite[0] = -1f;
        float[] Stored(float[] vector) => longQuery ? Normalized([.. vector]) : vector;
        var pair = new IndexPair(dimensions);
        pair.Add(Stored(close));
        pair.Add(Stored(best));
        for (int i = 2; i < MinEntries; i++)
        {
            pair.Add(opposite);
        }

        // Which of the two wins depends on the order the processor adds in, so only the agreement is checked.
        pair.AssertSameResult(longQuery ? best : Normalized([.. best]), 0.9f, mustHit: true, queryNorm: 1f);
    }

    [Theory]
    [InlineData(2e30f, 3e30f, 1f)] // the first match must not raise the limit past the "never ruled out" mark
    [InlineData(-1.002f, -1.001f, -1f)] // the scorer raises both to -1, which satisfies the threshold
    public void Scores_Outside_The_Cosine_Range_Give_The_Flat_Result(float first, float others, float threshold)
    {
        const int dimensions = 192;
        float[] axis = new float[dimensions];
        axis[0] = 1f;
        var pair = new IndexPair(dimensions);
        for (int i = 0; i < MinEntries; i++)
        {
            pair.Add(Scaled(axis, i == 0 ? first : others));
        }

        pair.AssertSameResult(axis, threshold, mustHit: true);
    }

    [Fact]
    public void Invalid_Calls_Are_Rejected_And_Change_Nothing()
    {
        const int dimensions = 192;
        var random = new Random(3);
        var pair = new IndexPair(dimensions);
        float[] first = Normalized(Noise(random, dimensions));
        for (int i = 0; i < MinEntries; i++)
        {
            pair.Add(i == 0 ? first : Noise(random, dimensions));
        }

        Assert.Throws<ArgumentException>(() => pair.TwoStep.Replace(0, first[..64]));
        Assert.Throws<ArgumentException>(() => pair.TwoStep.Add(first[..64]));
        Assert.Throws<ArgumentException>(() => pair.TwoStep.TryFindBest(first.AsSpan(0, 191), 1f, 1f, new long[MinEntries], 0, out _));
        Assert.Throws<ArgumentException>(() => pair.TwoStep.TryFindBest([.. first, 0f], 1f, 1f, new long[MinEntries], 0, out _));
        int blocks = pair.TwoStep.CompressedBlockCount;
        foreach (int slot in new[] { -1, MinEntries })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => pair.TwoStep.Replace(slot, first));
            Assert.Throws<ArgumentOutOfRangeException>(() => pair.TwoStep.RemoveAt(slot));
        }

        Assert.Equal(blocks, pair.TwoStep.CompressedBlockCount);

        Assert.Equal(new VectorMatch(0, 1f), pair.AssertSameResult(first, 1f, mustHit: true));
    }

    // Both vectors compress without error, so nothing but the limit itself makes up for the score being reported as 1.
    [Fact]
    public void A_Nearly_Identical_Vector_Satisfies_A_Threshold_Of_One()
    {
        const int dimensions = 384;
        float[] query = Normalized([.. Enumerable.Repeat(127f, dimensions)]);
        float[] stored = Normalized([.. Enumerable.Range(0, dimensions).Select(i => i % 2 == 0 ? 127f : 126f)]);
        Assert.True(TensorPrimitives.Dot(query, stored) < 1f);
        var random = new Random(2);
        var pair = new IndexPair(dimensions);
        for (int i = 0; i < MinEntries; i++)
        {
            pair.Add(i == 100 ? stored : Noise(random, dimensions));
        }

        Assert.Equal(new VectorMatch(100, 1f), pair.AssertSameResult(query, 1f, mustHit: true));
    }

    [Fact]
    public void Tied_Scores_Give_The_First_Live_Slot()
    {
        const int dimensions = 256;
        var random = new Random(3);
        var pair = new IndexPair(dimensions);
        float[] tied = Noise(random, dimensions);
        for (int i = 0; i < MinEntries; i++)
        {
            pair.Add(i % 10 == 5 ? tied : Noise(random, dimensions), expiresAt: i < 20 ? Now : long.MaxValue);
        }

        VectorMatch best = pair.AssertSameResult(tied, 1f, mustHit: true);

        Assert.Equal(new VectorMatch(25, 1f), best); // 5 and 15 are expired
    }

    /// <summary>Two whole stores, one per index, see the same writes, removals, expiry and eviction and must answer alike.</summary>
    [Fact]
    public void A_Store_Answers_Like_One_With_The_Flat_Index()
    {
        const int dimensions = 256;
        var random = new Random(11);
        var time = new FakeTimeProvider();
        var options = new InMemoryStoreOptions { SimilarityThreshold = 0.8f, MaxEntries = 400, TimeProvider = time };
        var factory = new TwoStepVectorIndexFactory(new TwoStepIndexOptions { MinEntries = MinEntries });
        InMemoryStore flat = new(options);
        InMemoryStore twoStep = new(options, new InMemoryStoreComponents { VectorIndexFactory = factory });
        CacheScope scope = TestData.Scope(dimensions: dimensions);
        float[][] topics = [.. Enumerable.Range(0, 8).Select(_ => Noise(random, dimensions))];

        for (int step = 0; step < 3000; step++)
        {
            int topic = random.Next(topics.Length);
            float[] vector = Near(random, topics[topic], 0.5f);
            string question = "question " + random.Next(700);
            var entry = new CacheEntryOptions { Tags = ["topic-" + topic], TimeToLive = TimeSpan.FromSeconds(random.Next(1, 3000)) };
            flat.Store(scope, question, TestData.Answer("a" + step), vector, entry);
            twoStep.Store(scope, question, TestData.Answer("a" + step), vector, entry);
            if (step % 250 == 249)
            {
                Assert.Equal(flat.RemoveByTag(scope, "topic-" + topic), twoStep.RemoveByTag(scope, "topic-" + topic));
            }

            time.Advance(TimeSpan.FromSeconds(1));
            float[] query = Near(random, topics[random.Next(topics.Length)], 0.4f);
            CacheLookupResult expected = flat.FindSimilar(scope, query);
            CacheLookupResult actual = twoStep.FindSimilar(scope, query);
            Assert.Equal((expected.IsHit, expected.Similarity, expected.Entry?.Response.Text), (actual.IsHit, actual.Similarity, actual.Entry?.Response.Text));
        }
    }

    private static float[] Noise(Random random, int dimensions)
    {
        float[] vector = new float[dimensions];
        for (int i = 0; i < dimensions; i++)
        {
            vector[i] = (random.NextSingle() + random.NextSingle() + random.NextSingle()) - 1.5f;
        }

        return Normalized(vector);
    }

    /// <summary>A unit vector close to <paramref name="topic"/>: <paramref name="distance"/> is how much noise is mixed in.</summary>
    private static float[] Near(Random random, float[] topic, float distance)
    {
        float[] vector = Scaled(Noise(random, topic.Length), distance);
        TensorPrimitives.Add(vector, topic, vector);
        return Normalized(vector);
    }

    private static float[] Scaled(float[] vector, float factor)
    {
        float[] result = new float[vector.Length];
        TensorPrimitives.Multiply(vector, factor, result);
        return result;
    }

    private static float[] Normalized(float[] vector)
    {
        TensorPrimitives.Divide(vector, TensorPrimitives.Norm(vector), vector);
        return vector;
    }

    /// <summary>A flat and a two-step index that see the same changes, with the expiry timestamps a partition would keep.</summary>
    private sealed class IndexPair(int dimensions)
    {
        private readonly IVectorIndex _flat = new FlatVectorIndexFactory().Create(dimensions);
        private readonly TwoStepVectorIndex _twoStep = CreateTwoStep(dimensions);
        private readonly List<long> _expiresAt = [];

        public TwoStepVectorIndex TwoStep => _twoStep;

        /// <summary>Not through the factory, which returns a flat index on processors without fast byte instructions.</summary>
        private static TwoStepVectorIndex CreateTwoStep(int dimensions)
        {
            Assert.True(TwoStepLayout.TryCreate(dimensions, null, out TwoStepLayout layout));
            return new TwoStepVectorIndex(layout, MinEntries);
        }

        public void Add(float[] vector, long expiresAt = long.MaxValue)
        {
            Assert.Equal(_flat.Add(vector), _twoStep.Add(vector));
            _expiresAt.Add(expiresAt);
        }

        public void Change(Random random, int addPercent, float[][] topics)
        {
            float[] vector = Near(random, topics[random.Next(topics.Length)], random.NextSingle());
            long expiresAt = random.Next(5) == 0 ? Now - random.Next(2) : Now + 1;
            if (_flat.Count == 0 || random.Next(100) < addPercent)
            {
                Add(vector, expiresAt);
                return;
            }

            int slot = random.Next(_flat.Count);
            if (random.Next(4) == 0)
            {
                _flat.Replace(slot, vector);
                _twoStep.Replace(slot, vector);
                _expiresAt[slot] = expiresAt;
                return;
            }

            Assert.Equal(_flat.RemoveAt(slot), _twoStep.RemoveAt(slot));
            _expiresAt[slot] = _expiresAt[^1];
            _expiresAt.RemoveAt(_expiresAt.Count - 1);
        }

        public void Clear()
        {
            _flat.Clear();
            _twoStep.Clear();
            _expiresAt.Clear();
        }

        public VectorMatch AssertSameResult(float[] query, float threshold, bool mustHit = false, float? queryNorm = null)
        {
            float norm = queryNorm ?? TensorPrimitives.Norm(query);
            long[] expiresAt = [.. _expiresAt];
            bool expectedFound = _flat.TryFindBest(query, norm, threshold, expiresAt, Now, out VectorMatch expected);
            bool found = _twoStep.TryFindBest(query, norm, threshold, expiresAt, Now, out VectorMatch actual);
            Assert.Equal(_flat.Count, _twoStep.Count);
            Assert.Equal((expectedFound, expected), (found, actual));
            Assert.True(found || !mustHit, "The test data must produce a hit.");
            return actual;
        }
    }
}
