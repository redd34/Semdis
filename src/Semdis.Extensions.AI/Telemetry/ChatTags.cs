using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Observation;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Telemetry;

/// <summary>Metric and activity tag keys and the bounded values used with them.</summary>
public static class ChatTags
{
    /// <summary>The tag key <c>semdis.cache.name</c>.</summary>
    public const string CacheName = ChatConstants.Telemetry.Tags.CacheName;

    /// <summary>The tag key <c>semdis.mode</c>.</summary>
    public const string Mode = ChatConstants.Telemetry.Tags.Mode;

    /// <summary>The tag key <c>semdis.outcome</c>.</summary>
    public const string Outcome = ChatConstants.Telemetry.Tags.Outcome;

    /// <summary>The tag key <c>semdis.match</c>.</summary>
    public const string Match = ChatConstants.Telemetry.Tags.Match;

    /// <summary>The tag key <c>semdis.bypass.reason</c>.</summary>
    public const string BypassReason = ChatConstants.Telemetry.Tags.BypassReason;

    /// <summary>The tag key <c>semdis.streaming</c>.</summary>
    public const string Streaming = ChatConstants.Telemetry.Tags.Streaming;

    /// <summary>The tag key <c>semdis.stage</c>.</summary>
    public const string Stage = ChatConstants.Telemetry.Tags.Stage;

    /// <summary>The tag key <c>semdis.status</c>.</summary>
    public const string Status = ChatConstants.Telemetry.Tags.Status;

    /// <summary>The tag key <c>semdis.reason</c>.</summary>
    public const string Reason = ChatConstants.Telemetry.Tags.Reason;

    /// <summary>The tag key <c>semdis.admission.result</c>.</summary>
    public const string AdmissionResult = ChatConstants.Telemetry.Tags.AdmissionResult;

    /// <summary>The tag key <c>gen_ai.token.type</c>.</summary>
    public const string TokenType = ChatConstants.Telemetry.Tags.TokenType;

    /// <summary>The tag key <c>gen_ai.request.model</c>.</summary>
    public const string RequestModel = ChatConstants.Telemetry.Tags.RequestModel;

    /// <summary>The tag key <c>error.type</c>.</summary>
    public const string ErrorType = ChatConstants.Telemetry.Tags.ErrorType;

    /// <summary>The tag key <c>semdis.question</c>.</summary>
    public const string Question = ChatConstants.Telemetry.Tags.Question;

    /// <summary>The tag key <c>semdis.similarity</c>.</summary>
    public const string Similarity = ChatConstants.Telemetry.Tags.Similarity;

    /// <summary>The tag key <c>semdis.fallback.stage</c>.</summary>
    public const string FallbackStage = ChatConstants.Telemetry.Tags.FallbackStage;

    /// <summary>The tag key <c>semdis.fallback.reason</c>.</summary>
    public const string FallbackReason = ChatConstants.Telemetry.Tags.FallbackReason;

    /// <summary>The boxed value <see langword="true"/>, shared so tagging does not allocate.</summary>
    public static readonly object True = true;

    /// <summary>The boxed value <see langword="false"/>, shared so tagging does not allocate.</summary>
    public static readonly object False = false;

    /// <summary>Boxes a boolean without allocating.</summary>
    /// <param name="value">The value.</param>
    /// <returns>A shared boxed value.</returns>
    public static object Box(bool value) => value ? True : False;

    /// <summary>Gets the bounded outcome tag value of an outcome kind.</summary>
    /// <param name="kind">The value to name.</param>
    /// <returns>The tag value.</returns>
    public static string OutcomeName(ChatOutcomeKind kind) => kind switch
    {
        ChatOutcomeKind.Bypassed => ChatConstants.Telemetry.Values.OutcomeBypassed,
        ChatOutcomeKind.WouldHitExact or ChatOutcomeKind.WouldHitSemantic => ChatConstants.Telemetry.Values.OutcomeWouldHit,
        ChatOutcomeKind.WouldMiss => ChatConstants.Telemetry.Values.OutcomeWouldMiss,
        ChatOutcomeKind.CacheUnavailable => ChatConstants.Telemetry.Values.OutcomeCacheUnavailable,
        ChatOutcomeKind.ServedExact or ChatOutcomeKind.ServedSemantic => ChatConstants.Telemetry.Values.OutcomeServed,
        ChatOutcomeKind.HitRejected => ChatConstants.Telemetry.Values.OutcomeHitRejected,
        _ => ChatConstants.Telemetry.Values.Other,
    };

    /// <summary>Gets the bounded match tag value of an outcome kind.</summary>
    /// <param name="kind">The value to name.</param>
    /// <returns>The tag value.</returns>
    public static string MatchName(ChatOutcomeKind kind) => kind switch
    {
        ChatOutcomeKind.WouldHitExact or ChatOutcomeKind.ServedExact => ChatConstants.Telemetry.Values.MatchExact,
        ChatOutcomeKind.WouldHitSemantic or ChatOutcomeKind.ServedSemantic => ChatConstants.Telemetry.Values.MatchSemantic,
        _ => ChatConstants.Telemetry.Values.MatchNone,
    };

    /// <summary>Gets the bounded mode tag value of a mode.</summary>
    /// <param name="mode">The value to name.</param>
    /// <returns>The tag value.</returns>
    public static string ModeName(SemdisChatMode mode) => mode switch
    {
        SemdisChatMode.Bypass => ChatConstants.Telemetry.Values.ModeBypass,
        SemdisChatMode.Observe => ChatConstants.Telemetry.Values.ModeObserve,
        SemdisChatMode.Serve => ChatConstants.Telemetry.Values.ModeServe,
        _ => ChatConstants.Telemetry.Values.Other,
    };

    /// <summary>Gets the bounded admission tag value of an admission result.</summary>
    /// <param name="result">The value to name.</param>
    /// <returns>The tag value.</returns>
    public static string AdmissionName(ChatAdmissionResult result) => result switch
    {
        ChatAdmissionResult.NotApplicable => ChatConstants.Telemetry.Values.AdmissionNotApplicable,
        ChatAdmissionResult.Stored => ChatConstants.Telemetry.Values.AdmissionStored,
        ChatAdmissionResult.Replaced => ChatConstants.Telemetry.Values.AdmissionReplaced,
        ChatAdmissionResult.RejectedByPolicy => ChatConstants.Telemetry.Values.AdmissionRejectedByPolicy,
        ChatAdmissionResult.RejectedStaleScope => ChatConstants.Telemetry.Values.AdmissionRejectedStaleScope,
        ChatAdmissionResult.RejectedTooLarge => ChatConstants.Telemetry.Values.AdmissionRejectedTooLarge,
        ChatAdmissionResult.SkippedWouldHit => ChatConstants.Telemetry.Values.AdmissionSkippedWouldHit,
        ChatAdmissionResult.SkippedIncomplete => ChatConstants.Telemetry.Values.AdmissionSkippedIncomplete,
        ChatAdmissionResult.SkippedModeChanged => ChatConstants.Telemetry.Values.AdmissionSkippedModeChanged,
        ChatAdmissionResult.Failed => ChatConstants.Telemetry.Values.AdmissionFailed,
        ChatAdmissionResult.TimedOut => ChatConstants.Telemetry.Values.AdmissionTimedOut,
        _ => ChatConstants.Telemetry.Values.Other,
    };
}
