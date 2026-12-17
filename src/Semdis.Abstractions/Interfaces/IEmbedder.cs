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
}
