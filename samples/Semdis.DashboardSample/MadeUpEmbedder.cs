using System.Globalization;
using Microsoft.Extensions.AI;
using Semdis.DashboardSample.Constants;

namespace Semdis.DashboardSample;

/// <summary>Turns the number in a question into a vector, with a little noise per wording, so the same problem in other words is a close match.</summary>
public class MadeUpEmbedder : IEmbeddingGenerator<string, Embedding<float>>
{
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(static value => new Embedding<float>(Embed(value)))));
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceType == typeof(EmbeddingGeneratorMetadata)
            ? new EmbeddingGeneratorMetadata(nameof(MadeUpEmbedder), null, SampleConstants.Embedder.ModelId, SampleConstants.Embedder.Dimensions)
            : null;
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Nothing to release: the embedder holds no resources.</summary>
    protected virtual void Dispose(bool disposing)
    {
    }

#pragma warning disable CA5394, S2245 // A fixed seed is the point: the same text must always give the same vector.
    private static float[] Embed(string text)
    {
        _ = int.TryParse(string.Concat(text.Where(char.IsAsciiDigit)), CultureInfo.InvariantCulture, out int topic);
        var meaning = new Random(topic);
        var wording = new Random(text.Length);
        float[] vector = new float[SampleConstants.Embedder.Dimensions];
        for (int i = 0; i < vector.Length; i++)
        {
            vector[i] = (meaning.NextSingle() - 0.5f) + (SampleConstants.Embedder.WordNoise * (wording.NextSingle() - 0.5f));
        }

        return vector;
    }
#pragma warning restore CA5394, S2245
}
