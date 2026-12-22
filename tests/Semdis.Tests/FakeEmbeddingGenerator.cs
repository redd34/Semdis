using Microsoft.Extensions.AI;

namespace Semdis.Tests;

/// <summary>Deterministic 8-dimensional bag-of-words embeddings with MEAI metadata and a call counter.</summary>
internal sealed class FakeEmbeddingGenerator(string modelId = "fake-8d", int dimensions = 8, bool reportMetadata = true, bool reportDimensions = true) : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly int? _reportedDimensions = reportDimensions ? dimensions : null;
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var result = new GeneratedEmbeddings<Embedding<float>>();
        foreach (string value in values)
        {
            Interlocked.Increment(ref _calls);
            float[] vector = new float[dimensions];
            foreach (string word in value.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                vector[(int)((uint)word.Length * 2654435761u % (uint)dimensions)] += 1f;
                vector[Math.Abs(word[0] % dimensions)] += 0.5f;
            }

            result.Add(new Embedding<float>(vector));
        }

        return Task.FromResult(result);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        reportMetadata && serviceType == typeof(EmbeddingGeneratorMetadata) && serviceKey is null
            ? new EmbeddingGeneratorMetadata("fake", null, modelId, _reportedDimensions)
            : null;

    public void Dispose()
    {
    }
}
