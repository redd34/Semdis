namespace Semdis;

/// <summary>Metric and activity tag keys and the bounded values used with them.</summary>
internal static class ChatTags
{
    public const string CacheName = "semdis.cache.name";
    public const string Mode = "semdis.mode";
    public const string Outcome = "semdis.outcome";
    public const string Match = "semdis.match";
    public const string BypassReason = "semdis.bypass.reason";
    public const string Streaming = "semdis.streaming";
    public const string Stage = "semdis.stage";
    public const string Status = "semdis.status";
    public const string Reason = "semdis.reason";
    public const string AdmissionResult = "semdis.admission.result";
    public const string TokenType = "gen_ai.token.type";
    public const string RequestModel = "gen_ai.request.model";
    public const string ErrorType = "error.type";
    public const string Question = "semdis.question";
    public const string Similarity = "semdis.similarity";
    public const string FallbackStage = "semdis.fallback.stage";
    public const string FallbackReason = "semdis.fallback.reason";

    public static readonly object True = true;
    public static readonly object False = false;

    public static object Box(bool value) => value ? True : False;

    public static string OutcomeName(ChatOutcomeKind kind) => kind switch
    {
        ChatOutcomeKind.Bypassed => "bypassed",
        ChatOutcomeKind.WouldHitExact or ChatOutcomeKind.WouldHitSemantic => "would_hit",
        ChatOutcomeKind.WouldMiss => "would_miss",
        ChatOutcomeKind.CacheUnavailable => "cache_unavailable",
        _ => "other",
    };

    public static string MatchName(ChatOutcomeKind kind) => kind switch
    {
        ChatOutcomeKind.WouldHitExact => "exact",
        ChatOutcomeKind.WouldHitSemantic => "semantic",
        _ => "none",
    };

    public static string ModeName(SemdisChatMode mode) => mode switch
    {
        SemdisChatMode.Bypass => "bypass",
        SemdisChatMode.Observe => "observe",
        _ => "other",
    };

    public static string AdmissionName(ChatAdmissionResult result) => result switch
    {
        ChatAdmissionResult.NotApplicable => "not_applicable",
        ChatAdmissionResult.Stored => "stored",
        ChatAdmissionResult.Replaced => "replaced",
        ChatAdmissionResult.RejectedByPolicy => "rejected_by_policy",
        ChatAdmissionResult.RejectedStaleScope => "rejected_stale_scope",
        ChatAdmissionResult.RejectedTooLarge => "rejected_too_large",
        ChatAdmissionResult.SkippedWouldHit => "skipped_would_hit",
        ChatAdmissionResult.SkippedIncomplete => "skipped_incomplete",
        ChatAdmissionResult.SkippedModeChanged => "skipped_mode_changed",
        ChatAdmissionResult.Failed => "failed",
        ChatAdmissionResult.TimedOut => "timed_out",
        _ => "other",
    };
}
