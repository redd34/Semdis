namespace Semdis.Abstractions.Embeddings;

/// <summary>Identifies an embedding model: part of every scope the facade builds.</summary>
/// <param name="ModelId">The model identifier.</param>
/// <param name="Dimensions">The vector length.</param>
public readonly record struct EmbedderIdentity(string ModelId, int Dimensions);
