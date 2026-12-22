// The proposed addition to Semdis.Testing. It uses Semdis.Abstractions only; an index author writes one line per index.
using Semdis.Abstractions.Indexing;
using Semdis.Abstractions.Interfaces;

namespace Spike;

public abstract class VectorIndexConformanceTests
{
    /// <summary>Raise both for an index that only switches strategy above a size.</summary>
    protected virtual int Dimensions => 8;

    protected virtual int InitialEntries => 0;

    protected abstract IVectorIndexFactory CreateFactory();

    /// <summary>Random Add, Replace, RemoveAt and Clear, each answer compared with a plain brute force over a model list.</summary>
    [Fact]
    public void AgreesWithBruteForceUnderRandomChanges()
    {
        var random = new Random(1);
        IVectorIndex index = CreateFactory().Create(Dimensions);
        var model = new List<(float[] Vector, long ExpiresAt)>();
        for (int i = 0; i < InitialEntries; i++)
        {
            float[] v = Unit(random);
            index.Add(v);
            model.Add((v, long.MaxValue));
        }

        for (int step = 0; step < 5000; step++)
        {
            int op = random.Next(100);
            if (op < 40 || model.Count == 0)
            {
                var item = (Unit(random), random.Next(5) == 0 ? (long)random.Next(1000) : long.MaxValue);
                Assert.Equal(model.Count, index.Add(item.Item1));
                model.Add(item);
            }
            else if (op < 55)
            {
                int slot = random.Next(model.Count);
                float[] v = Unit(random);
                index.Replace(slot, v);
                model[slot] = (v, model[slot].ExpiresAt);
            }
            else if (op < 70)
            {
                int slot = random.Next(model.Count), last = model.Count - 1;
                Assert.Equal(slot == last ? -1 : last, index.RemoveAt(slot));
                model[slot] = model[last];
                model.RemoveAt(last);
            }
            else if (op == 70 && random.Next(10) == 0)
            {
                index.Clear();
                model.Clear();
            }

            Assert.Equal(model.Count, index.Count);
            Check(index, model, random, step);
        }
    }

    private void Check(IVectorIndex index, List<(float[] Vector, long ExpiresAt)> model, Random random, int step)
    {
        float[] query = Unit(random);
        float scale = 0.1f + (random.NextSingle() * 10f); // the query is not unit length
        for (int d = 0; d < Dimensions; d++) { query[d] *= scale; }
        float norm = MathF.Sqrt(query.Sum(x => x * x));
        long now = random.Next(1000);
        float minimum = random.NextSingle() * 0.8f;

        var scores = model.Select(m => m.ExpiresAt > now ? m.Vector.Zip(query, (a, b) => a * b).Sum() / norm : float.NegativeInfinity).ToArray();
        float expected = scores.Length == 0 ? float.NegativeInfinity : scores.Max();
        bool found = index.TryFindBest(query, norm, minimum, model.Select(m => m.ExpiresAt).ToArray(), now, out VectorMatch best);

        // Scores within 1e-4 of the threshold may round either way.
        if (MathF.Abs(expected - minimum) > 1e-4f)
        {
            Assert.True(found == expected >= minimum, $"step {step}: found={found}, best score should be {expected:0.000}, threshold {minimum:0.000}");
        }

        if (found)
        {
            Assert.True(MathF.Abs(best.Score - scores[best.Slot]) < 1e-4f, $"step {step}: slot {best.Slot} reported {best.Score:0.000}, its vector scores {scores[best.Slot]:0.000}");
            Assert.True(MathF.Abs(best.Score - expected) < 1e-4f, $"step {step}: returned {best.Score:0.000}, the closest is {expected:0.000}");
        }
    }

    private float[] Unit(Random random)
    {
        var v = new float[Dimensions];
        for (int d = 0; d < Dimensions; d++) { v[d] = (random.NextSingle() * 2f) - 1f; }
        float n = MathF.Sqrt(v.Sum(x => x * x));
        for (int d = 0; d < Dimensions; d++) { v[d] /= n; }
        return v;
    }
}

// Controls: the two shipped indexes. The two-step run starts above MinEntries so its compressed path is used.
public sealed class IndexKit_ShippedFlat : VectorIndexConformanceTests { protected override IVectorIndexFactory CreateFactory() => new Semdis.InMemory.Indexing.FlatVectorIndexFactory(); }
public sealed class IndexKit_ShippedTwoStep : VectorIndexConformanceTests { protected override IVectorIndexFactory CreateFactory() => new Semdis.InMemory.Indexing.TwoStepVectorIndexFactory(new() { MinEntries = 128 }); protected override int Dimensions => 256; protected override int InitialEntries => 400; }
public sealed class IndexKit_None : VectorIndexConformanceTests { protected override IVectorIndexFactory CreateFactory() => new ListIndexFactory(Bug.None); }
public sealed class IndexKit_RemoveAtForgetsToMoveLast : VectorIndexConformanceTests { protected override IVectorIndexFactory CreateFactory() => new ListIndexFactory(Bug.RemoveAtForgetsToMoveLast); }
public sealed class IndexKit_ReplaceIgnored : VectorIndexConformanceTests { protected override IVectorIndexFactory CreateFactory() => new ListIndexFactory(Bug.ReplaceIgnored); }
public sealed class IndexKit_IgnoresQueryNorm : VectorIndexConformanceTests { protected override IVectorIndexFactory CreateFactory() => new ListIndexFactory(Bug.IgnoresQueryNorm); }
public sealed class IndexKit_IgnoresExpiry : VectorIndexConformanceTests { protected override IVectorIndexFactory CreateFactory() => new ListIndexFactory(Bug.IgnoresExpiry); }
