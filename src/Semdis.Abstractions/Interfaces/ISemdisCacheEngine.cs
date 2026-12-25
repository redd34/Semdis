namespace Semdis.Abstractions.Interfaces;

/// <summary>
/// Exposes the stages behind a cache (embedder and engine) to integrations that need separate deadlines and one embedding per miss.
/// </summary>
/// <remarks>
/// <see cref="ISemdisCache"/> remains the primary entry point. An integration such as the chat middleware runs <see cref="IEmbedder.EmbedAsync"/>,
/// then <see cref="ISemdisStore.FindExactAsync"/> and <see cref="ISemdisStore.FindSimilarAsync"/> itself, so it can bound each stage separately.
/// </remarks>
public interface ISemdisCacheEngine
{
    /// <summary>Gets the cache name.</summary>
    string Name { get; }

    /// <summary>Gets the engine behind this cache.</summary>
    ISemdisStore Store { get; }

    /// <summary>Gets the embedder.</summary>
    IEmbedder Embedder { get; }

    /// <summary>Gets a value indicating whether the cache saves the sources of answers. When it does not, the chat middleware does not cache an answer with citations.</summary>
    /// <remarks>A cache that wraps another one must pass this on. The default is <see langword="false"/>, which never loses a citation.</remarks>
    bool KeepsSources => false;
}
