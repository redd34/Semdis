using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests.Support;

/// <summary>Deterministic 8-dimensional bag-of-words embeddings with MEAI metadata.</summary>
internal sealed class FakeEmbeddingGenerator(string modelId = "fake-8d", int dimensions = 8) : IEmbeddingGenerator<string, Embedding<float>>
{
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var result = new GeneratedEmbeddings<Embedding<float>>();
        foreach (string value in values)
        {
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
        serviceType == typeof(EmbeddingGeneratorMetadata) && serviceKey is null ? new EmbeddingGeneratorMetadata("fake", null, modelId, dimensions) : null;

    public void Dispose()
    {
    }
}
