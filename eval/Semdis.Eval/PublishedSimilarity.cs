namespace Semdis.Eval;

/// <summary>A similarity that a model's own page publishes, to prove that the tokenizer and the pooling are right.</summary>
/// <param name="First">The first text.</param>
/// <param name="Second">The second text.</param>
/// <param name="Similarity">The published cosine similarity.</param>
public sealed record PublishedSimilarity(string First, string Second, float Similarity);
