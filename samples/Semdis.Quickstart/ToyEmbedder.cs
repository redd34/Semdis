using Microsoft.Extensions.AI;
using Semdis.Quickstart.Constants;

namespace Semdis.Quickstart;

/// <summary>
/// A tiny fake embedder so the quickstart runs with no API key and no network.
/// It counts known words per meaning, so reworded questions get similar vectors. Use a real embedder in production.
/// </summary>
public class ToyEmbedder : IEmbeddingGenerator<string, Embedding<float>>
{
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        var result = new GeneratedEmbeddings<Embedding<float>>();
        foreach (string value in values)
        {
            result.Add(new Embedding<float>(Embed(value)));
        }

        return Task.FromResult(result);
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceType == typeof(EmbeddingGeneratorMetadata)
            ? new EmbeddingGeneratorMetadata(nameof(ToyEmbedder), null, QuickstartConstants.Embedder.ModelId, QuickstartConstants.Embedder.Dimensions)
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

    private static float[] Embed(string text)
    {
        var vector = new float[QuickstartConstants.Embedder.Dimensions];
        string[] words = text.Split([' ', ',', '.', '?', '!'], StringSplitOptions.RemoveEmptyEntries);
        bool known = false;
        foreach (string word in words)
        {
            if (QuickstartConstants.s_wordDimensions.TryGetValue(word.ToLowerInvariant(), out int dimension))
            {
                vector[dimension] += 1f;
                known = true;
            }
        }

        if (!known)
        {
            vector[QuickstartConstants.Embedder.UnknownDimension] = 1f;
        }

        return vector;
    }
}
