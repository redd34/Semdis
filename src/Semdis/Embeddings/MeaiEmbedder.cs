using Microsoft.Extensions.AI;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;

namespace Semdis.Embeddings;

/// <summary>Adapts a Microsoft.Extensions.AI embedding generator to <see cref="IEmbedder"/>. The only class that touches MEAI types.</summary>
/// <param name="generator">The generator.</param>
/// <param name="identity">The resolved model id and dimensions.</param>
public class MeaiEmbedder(IEmbeddingGenerator<string, Embedding<float>> generator, EmbedderIdentity identity) : IEmbedder
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> _generator = generator ?? throw new ArgumentNullException(nameof(generator));

    /// <inheritdoc/>
    public EmbedderIdentity Identity { get; } = identity;

    /// <inheritdoc/>
    public async ValueTask<ReadOnlyMemory<float>> EmbedAsync(string text, CancellationToken cancellationToken = default)
    {
        ReadOnlyMemory<float> vector = await _generator.GenerateVectorAsync(text, cancellationToken: cancellationToken).ConfigureAwait(false);
        return Checked(vector);
    }

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyList<ReadOnlyMemory<float>>> EmbedManyAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        GeneratedEmbeddings<Embedding<float>> embeddings = await _generator.GenerateAsync(texts, cancellationToken: cancellationToken).ConfigureAwait(false);
        return [.. embeddings.Select(embedding => Checked(embedding.Vector))];
    }

    private ReadOnlyMemory<float> Checked(ReadOnlyMemory<float> vector) => vector.Length == Identity.Dimensions
        ? vector
        : throw new InvalidOperationException(
            $"The embedding generator returned {vector.Length} dimensions but model '{Identity.ModelId}' is configured for {Identity.Dimensions}. Fix Embedding:Dimensions or the generator.");
}
