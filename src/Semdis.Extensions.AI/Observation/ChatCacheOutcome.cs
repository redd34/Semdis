using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Observation;

/// <summary>
/// What the middleware did and measured for one request. There is deliberately no tenant, scope, fingerprint or vector member.
/// <see cref="MatchedEntry"/> and <see cref="StoredEntry"/> can remove an entry without showing any of them.
/// <see cref="MatchedUsage"/> says how many tokens a hit saved, or would have saved.
/// </summary>
public readonly record struct ChatCacheOutcome
{
    /// <summary>Gets the cache name.</summary>
    public required string CacheName { get; init; }

    /// <summary>Gets the mode in force for the request.</summary>
    public required SemdisChatMode Mode { get; init; }

    /// <summary>Gets what the cache would have done.</summary>
    public required ChatOutcomeKind Kind { get; init; }

    /// <summary>Gets why the request bypassed, when it did.</summary>
    public BypassReason? BypassReason { get; init; }

    /// <summary>Gets a value indicating whether the call was a streaming call.</summary>
    public bool Streaming { get; init; }

    /// <summary>Gets how a would-hit matched.</summary>
    public CacheMatchKind? MatchKind { get; init; }

    /// <summary>Gets the similarity of a would-hit.</summary>
    public float? Similarity { get; init; }

    /// <summary>Gets the id of the entry a would-hit matched.</summary>
    public Guid? MatchedEntryId { get; init; }

    /// <summary>Gets a handle that removes the entry a hit matched (served, would-hit or rejected), or <see langword="null"/> when nothing matched.</summary>
    public IChatEntryHandle? MatchedEntry { get; init; }

    /// <summary>
    /// Gets how old the matched entry was, or <see langword="null"/> when nothing matched or its age is not known.
    /// It is set in Observe mode too, to help choose <see cref="SemdisChatOptions.MaxServedAge"/>. It is never a metric tag.
    /// </summary>
    public TimeSpan? MatchedEntryAge { get; init; }

    /// <summary>
    /// Gets the tokens the matched answer cost when the provider wrote it, or <see langword="null"/> when nothing matched or they are not known.
    /// For <see cref="ChatOutcomeKind.ServedExact"/> and <see cref="ChatOutcomeKind.ServedSemantic"/> they are the tokens saved, and for a would-hit
    /// those that <see cref="SemdisChatMode.Serve"/> would save. After a semantic match that is an estimate: this question would have cost a little more or less.
    /// </summary>
    public TokenUsage? MatchedUsage { get; init; }

    /// <summary>
    /// Gets a handle that removes the entry this request stored or replaced, or <see langword="null"/> when it stored nothing.
    /// It is also <see langword="null"/> when a write was given up at its deadline, although such a write may still reach the store.
    /// </summary>
    public IChatEntryHandle? StoredEntry { get; init; }

    /// <summary>
    /// Gets why a hit was rejected, when <see cref="Kind"/> is <see cref="ChatOutcomeKind.HitRejected"/>; otherwise <see langword="null"/>.
    /// For observers and logs only: verifier codes are not bounded, so it is never a metric tag.
    /// </summary>
    public string? RejectionCode { get; init; }

    /// <summary>Gets what happened to admission.</summary>
    public ChatAdmissionResult Admission { get; init; }

    /// <summary>Gets a short code that explains an admission decision.</summary>
    public string? AdmissionCode { get; init; }

    /// <summary>Gets how the provider call ended.</summary>
    public ChatProviderResult ProviderResult { get; init; }

    /// <summary>Gets the stage that fell back: scope, exact, embedding, semantic, admission, probe, eligibility or fingerprint.</summary>
    public string? FallbackStage { get; init; }

    /// <summary>Gets why the stage fell back: timeout or error (or abandoned for a probe that was cancelled with its request).</summary>
    public string? FallbackReason { get; init; }

    /// <summary>Gets the model id.</summary>
    public string? ModelId { get; init; }

    /// <summary>Gets the input tokens of the fresh provider response, when reported.</summary>
    public long? InputTokens { get; init; }

    /// <summary>Gets the output tokens of the fresh provider response, when reported.</summary>
    public long? OutputTokens { get; init; }

    /// <summary>Gets what the middleware added to the caller's latency.</summary>
    public TimeSpan OverheadDuration { get; init; }

    /// <summary>Gets how long the probe ran.</summary>
    public TimeSpan ProbeDuration { get; init; }

    /// <summary>Gets how long the provider call took.</summary>
    public TimeSpan ProviderDuration { get; init; }

    /// <summary>Gets the question, only when <see cref="SemdisChatOptions.CaptureText"/> is on; truncated to <see cref="SemdisChatOptions.MaxCapturedChars"/>.</summary>
    public string? Question { get; init; }

    /// <summary>
    /// Gets the cached question that a would-hit, served or rejected hit matched, only when <see cref="SemdisChatOptions.CaptureText"/> is on; truncated to <see cref="SemdisChatOptions.MaxCapturedChars"/>.
    /// It is the text of an earlier request from the same scope, so it may have been written by another user. It is never added to metrics, traces or logs.
    /// </summary>
    public string? MatchedQuestion { get; init; }

    /// <summary>
    /// Gets the similarity of the closest cached question when it was below the threshold of the cache, or <see langword="null"/>.
    /// Only for a miss, and only when <see cref="SemdisChatOptions.NearMissFloor"/> is set and that question reached it.
    /// </summary>
    public float? NearMissSimilarity { get; init; }

    /// <summary>
    /// Gets that closest cached question, only when <see cref="SemdisChatOptions.CaptureText"/> is on as well; truncated to <see cref="SemdisChatOptions.MaxCapturedChars"/>.
    /// Like <see cref="MatchedQuestion"/> it may have been written by another user in the same scope, and is never added to metrics, traces or logs.
    /// </summary>
    public string? NearMissQuestion { get; init; }

    /// <summary>
    /// Gets both questions and both answers of a would-be semantic hit, only when <see cref="SemdisChatOptions.CaptureReviewSamples"/> is on, and only in Observe mode.
    /// It can hold the words of another user in the same scope, and is never added to metrics, traces or logs. <c>ToString</c> of the outcome prints them.
    /// </summary>
    public ChatReviewSample? Review { get; init; }
}
