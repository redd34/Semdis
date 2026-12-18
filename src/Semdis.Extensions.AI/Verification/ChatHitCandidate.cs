using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Eligibility;

namespace Semdis.Extensions.AI.Verification;

/// <summary>A cache hit that is about to be served: the request that asked and the cached answer that matched.</summary>
/// <param name="Request">A read-only snapshot of the request. Do not keep it after the call returns.</param>
/// <param name="CachedQuestion">The question the cached answer was stored for.</param>
/// <param name="CachedAnswer">The cached answer text.</param>
/// <param name="MatchKind">How the entry matched, exactly or semantically.</param>
/// <param name="Similarity">The similarity of the match.</param>
public readonly record struct ChatHitCandidate(ChatRequestView Request, string CachedQuestion, string CachedAnswer, CacheMatchKind MatchKind, float Similarity);
