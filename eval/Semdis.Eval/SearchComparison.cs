using System.Diagnostics;
using System.Globalization;
using System.Numerics.Tensors;
using System.Text;
using Semdis.Abstractions.Indexing;
using Semdis.Abstractions.Interfaces;
using Semdis.Eval.Constants;
using Semdis.InMemory.Indexing;

namespace Semdis.Eval;

/// <summary>
/// Times the two-step index against the flat scan on real embeddings, one thread, and checks that both give the same slot and score for
/// every lookup. Run it on the kind of machine you deploy to: the gain depends on the processor and the embedding model.
/// </summary>
public static class SearchComparison
{
    /// <summary>Runs the comparison and renders a Markdown table.</summary>
    /// <param name="vectors">At least 1,000 unit-length vectors. Some are held out as queries; the rest are stored.</param>
    /// <returns>The table, and whether every row passes: the same answers, the wanted speed-up at the median, and no slower at the 99th percentile.</returns>
    public static (string Markdown, bool Passed) Run(IReadOnlyList<float[]> vectors)
    {
        ArgumentNullException.ThrowIfNull(vectors);
        if (vectors.Count < EvalConstants.SearchGate.MinQuestions)
        {
            throw new ArgumentException(EvalConstants.SearchGate.TooFew, nameof(vectors));
        }

        int every = vectors.Count / EvalConstants.SearchGate.Queries;
        bool IsQuery(int i) => i % every == 0 && i / every < EvalConstants.SearchGate.Queries;
        float[][] queries = [.. vectors.Where((_, i) => IsQuery(i))];

        // Fresh copies lie next to each other in memory, which favours the flat scan. A real cache spreads its vectors out.
        float[][] stored = [.. vectors.Where((_, i) => !IsQuery(i)).Select(vector => vector.ToArray())];
        int dimensions = stored[0].Length;
        IVectorIndex flat = Fill(new FlatVectorIndexFactory(), stored);
        IVectorIndex twoStep = Fill(new TwoStepVectorIndexFactory(), stored);
        long[] expiresAt = new long[stored.Length];
        Array.Fill(expiresAt, long.MaxValue);

        var table = new StringBuilder(EvalConstants.SearchGate.TableHeader);
        bool passed = true;
        foreach (float threshold in EvalConstants.SearchGate.s_searchThresholds)
        {
            (double[] flatTimes, VectorMatch?[] expected) = Time(flat, queries, threshold, expiresAt);
            (double[] twoStepTimes, VectorMatch?[] actual) = Time(twoStep, queries, threshold, expiresAt);
            int different = expected.Zip(actual).Count(pair => pair.First != pair.Second);
            double speedup = Percentile(flatTimes, 0.5) / Percentile(twoStepTimes, 0.5);
            passed &= different == 0
                && speedup >= EvalConstants.SearchGate.RequiredSpeedup
                && Percentile(twoStepTimes, 0.99) <= Percentile(flatTimes, 0.99);
            table.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| {stored.Length:N0} x {dimensions} | {threshold:F2} | {expected.Take(queries.Length).Count(match => match is not null)} | {Percentile(flatTimes, 0.5):N0} ({Percentile(flatTimes, 0.99):N0}) | {Percentile(twoStepTimes, 0.5):N0} ({Percentile(twoStepTimes, 0.99):N0}) | {speedup:F1}x | {different} |"));
        }

        return (table.ToString(), passed);
    }

    private static IVectorIndex Fill(IVectorIndexFactory factory, float[][] vectors)
    {
        IVectorIndex index = factory.Create(vectors[0].Length);
        foreach (float[] vector in vectors)
        {
            index.Add(vector);
        }

        return index;
    }

    /// <summary>Microseconds per lookup, sorted, and the answer to every lookup in order. A warm-up comes first and is not counted.</summary>
    private static (double[] Times, VectorMatch?[] Answers) Time(IVectorIndex index, float[][] queries, float threshold, long[] expiresAt)
    {
        var answers = new List<VectorMatch?>();
        var times = new List<double>();
        long warmUpStart = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(warmUpStart) < EvalConstants.SearchGate.s_warmUp)
        {
            foreach (float[] query in queries)
            {
                index.TryFindBest(query, TensorPrimitives.Norm(query), threshold, expiresAt, now: 0, out _);
            }
        }

        for (int round = 0; round < EvalConstants.SearchGate.Rounds; round++)
        {
            for (int i = 0; i < queries.Length; i++)
            {
                float norm = TensorPrimitives.Norm(queries[i]);
                long start = Stopwatch.GetTimestamp();
                bool found = index.TryFindBest(queries[i], norm, threshold, expiresAt, now: 0, out VectorMatch best);
                times.Add(Stopwatch.GetElapsedTime(start).TotalMicroseconds);
                answers.Add(found ? best : null);
            }
        }

        return ([.. times.Order()], [.. answers]);
    }

    private static double Percentile(double[] sorted, double share) => sorted[(int)((sorted.Length - 1) * share)];
}
