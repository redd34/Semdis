namespace Semdis;

/// <summary>Embedding model settings. Values override what the generator's metadata reports; a conflict fails validation.</summary>
public sealed class SemdisEmbeddingOptions
{
    /// <summary>Gets or sets the model id folded into every scope. Defaults to the generator's metadata.</summary>
    public string? ModelId { get; set; }

    /// <summary>Gets or sets the vector length. Defaults to the generator's metadata.</summary>
    public int? Dimensions { get; set; }

    /// <summary>Gets or sets the service key of the <c>IEmbeddingGenerator</c> to use.</summary>
    public string? GeneratorKey { get; set; }
}
