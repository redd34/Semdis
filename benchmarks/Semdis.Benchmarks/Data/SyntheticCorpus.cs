using Semdis.Abstractions.Scoping;
using Semdis.Benchmarks.Constants;

namespace Semdis.Benchmarks.Data;

#pragma warning disable S2245 // A seeded, repeatable random generator is the point here: benchmark data, nothing secret.

/// <summary>Deterministic fake questions and unit-length vectors. Same seed, same data, no network.</summary>
internal static class SyntheticCorpus
{
    internal static CacheScope CreateScope() => new()
    {
        TenantId = BenchmarkConstants.Scope.Tenant,
        AuthorizationScope = BenchmarkConstants.Scope.Authorization,
        KnowledgeRevision = BenchmarkConstants.Scope.Revision,
        RequestContext = BenchmarkConstants.Scope.RequestContext,
        EmbeddingModel = BenchmarkConstants.Scope.Model,
        EmbeddingDimensions = BenchmarkConstants.Corpus.Dimensions,
    };

    internal static string Question(int index) =>
        BenchmarkConstants.Corpus.QuestionPrefix + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + BenchmarkConstants.Corpus.QuestionSuffix;

    internal static float[][] CreateVectors(int count)
    {
        var random = new Random(BenchmarkConstants.Corpus.Seed);
        var vectors = new float[count][];
        for (int i = 0; i < count; i++)
        {
            vectors[i] = RandomUnitVector(random);
        }

        return vectors;
    }

    /// <summary>Returns a unit vector whose cosine similarity to <paramref name="source"/> is about <paramref name="similarity"/>.</summary>
    internal static float[] NearVector(float[] source, float similarity)
    {
        var random = new Random(BenchmarkConstants.Corpus.Seed + 1);
        float[] noise = RandomUnitVector(random);
        float dot = 0f;
        for (int i = 0; i < source.Length; i++)
        {
            dot += source[i] * noise[i];
        }

        // Make the noise perpendicular to the source, then mix: similarity * source + sqrt(1 - similarity^2) * perpendicular.
        var result = new float[source.Length];
        float perpendicularNorm = 0f;
        for (int i = 0; i < source.Length; i++)
        {
            noise[i] -= dot * source[i];
            perpendicularNorm += noise[i] * noise[i];
        }

        float scale = MathF.Sqrt(1f - (similarity * similarity)) / MathF.Sqrt(perpendicularNorm);
        for (int i = 0; i < source.Length; i++)
        {
            result[i] = (similarity * source[i]) + (scale * noise[i]);
        }

        return result;
    }

    internal static float[] CreateMissVector()
    {
        var random = new Random(BenchmarkConstants.Corpus.Seed + 2);
        return RandomUnitVector(random);
    }

    private static float[] RandomUnitVector(Random random)
    {
        var vector = new float[BenchmarkConstants.Corpus.Dimensions];
        float norm = 0f;
        for (int i = 0; i < vector.Length; i++)
        {
            vector[i] = (float)((random.NextDouble() * 2.0) - 1.0);
            norm += vector[i] * vector[i];
        }

        float inverse = 1f / MathF.Sqrt(norm);
        for (int i = 0; i < vector.Length; i++)
        {
            vector[i] *= inverse;
        }

        return vector;
    }
}
