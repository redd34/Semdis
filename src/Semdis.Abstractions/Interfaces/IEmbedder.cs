using Semdis.Abstractions.Embeddings;

namespace Semdis.Abstractions.Interfaces;

/// <summary>Turns text into embeddings. The facade depends on this port, never on a vendor type.</summary>
public interface IEmbedder
{
    /// <summary>Gets the model id and dimensions of the vectors this embedder returns.</summary>
    EmbedderIdentity Identity { get; }

    /// <summary>Embeds <paramref name="text"/>.</summary>
    /// <param name="text">The text.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A vector with <see cref="EmbedderIdentity.Dimensions"/> components.</returns>
    ValueTask<ReadOnlyMemory<float>> EmbedAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Embeds several texts, in one call to the model if the embedder can.</summary>
    /// <remarks>
    /// By default it calls <see cref="EmbedAsync"/> once for each text. Override it if your model takes many texts at once, and also in an embedder
    /// that wraps another one: without that, the batches of the inner embedder are lost.
    /// </remarks>
    /// <param name="texts">The texts.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>One vector for each text, in the same order.</returns>
    async ValueTask<IReadOnlyList<ReadOnlyMemory<float>>> EmbedManyAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var vectors = new ReadOnlyMemory<float>[texts.Count];
        for (int i = 0; i < vectors.Length; i++)
        {
            vectors[i] = await EmbedAsync(texts[i], cancellationToken).ConfigureAwait(false);
        }

        return vectors;
    }
}
