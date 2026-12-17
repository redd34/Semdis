using Microsoft.Extensions.AI;

namespace Semdis.Sample;

internal sealed class SampleGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var result = new GeneratedEmbeddings<Embedding<float>>();
        foreach (string value in values)
        {
            float[] v = new float[16];
            foreach (string w in value.Split(' ')) { v[Math.Abs(w.GetHashCode(StringComparison.Ordinal)) % 16] += 1; }
            result.Add(new Embedding<float>(v));
        }

        return Task.FromResult(result);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(EmbeddingGeneratorMetadata) ? new EmbeddingGeneratorMetadata("sample", null, "sample-16d", 16) : null;

    public void Dispose() { }
}
