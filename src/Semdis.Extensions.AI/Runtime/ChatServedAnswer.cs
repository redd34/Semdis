using Semdis.Abstractions.Results;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>A cached answer chosen to be served.</summary>
/// <param name="Text">The cached answer text.</param>
/// <param name="MatchKind">How the entry matched.</param>
/// <param name="Similarity">The similarity of the match.</param>
public readonly record struct ChatServedAnswer(string Text, CacheMatchKind MatchKind, float Similarity);
