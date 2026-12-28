using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Observation;

/// <summary>
/// A would-be semantic hit with the cached answer and the fresh one, so that a person or a model can decide whether the cached answer was right.
/// Enough of these decisions give a safe threshold: pass them to <c>ThresholdCalibrator</c>.
/// </summary>
/// <remarks>
/// It holds the text of an earlier request in the same scope, so another user may have written it. <c>ToString</c> prints all of it. Protect the place
/// you save samples in like the cache itself.
/// </remarks>
/// <param name="Question">The question of this request, truncated to <see cref="SemdisChatOptions.MaxCapturedChars"/> like the other texts.</param>
/// <param name="MatchedQuestion">The cached question it matched.</param>
/// <param name="Answer">The fresh answer of the provider, which the caller got.</param>
/// <param name="MatchedAnswer">The cached answer, which Serve mode would have returned instead.</param>
/// <param name="Similarity">The similarity of the two questions.</param>
public sealed record ChatReviewSample(string Question, string MatchedQuestion, string Answer, string MatchedAnswer, float Similarity);
