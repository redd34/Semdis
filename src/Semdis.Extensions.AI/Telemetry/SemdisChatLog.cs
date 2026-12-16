using Microsoft.Extensions.Logging;

namespace Semdis;

/// <summary>Source-generated log messages of the chat middleware (category <c>Semdis.Chat</c>, ids 2001-2099 reserved). No question text, tenant, scope, fingerprint or vector is ever logged here.</summary>
internal static partial class SemdisChatLog
{
    public const string Category = "Semdis.Chat";

    [LoggerMessage(EventId = 2001, EventName = "ChatBypassed", Level = LogLevel.Debug, Message = "Semdis chat request bypassed the cache on cache {Cache}: {Reason}")]
    public static partial void ChatBypassed(ILogger logger, string cache, string reason);

    [LoggerMessage(EventId = 2002, EventName = "ModeChanged", Level = LogLevel.Information, Message = "Semdis chat mode of cache {Cache} changed from {OldMode} to {NewMode}")]
    public static partial void ModeChanged(ILogger logger, string cache, string oldMode, string newMode);

    [LoggerMessage(EventId = 2003, EventName = "BypassToggleDisabled", Level = LogLevel.Warning, Message = "Semdis chat bypass rule {Toggle} is disabled on cache {Cache}: requests that rule protects are no longer bypassed")]
    public static partial void BypassToggleDisabled(ILogger logger, string cache, string toggle);

    [LoggerMessage(EventId = 2004, EventName = "ChatObserved", Level = LogLevel.Debug, Message = "Semdis chat on cache {Cache}: {Kind} match={MatchKind} similarity={Similarity} admission={Admission} streaming={Streaming} overheadMs={OverheadMs} providerMs={ProviderMs}")]
    public static partial void ChatObserved(ILogger logger, string cache, string kind, string matchKind, float similarity, string admission, bool streaming, double overheadMs, double providerMs);

    [LoggerMessage(EventId = 2005, EventName = "ScopeResolverFailed", Level = LogLevel.Warning, Message = "Semdis scope resolver failed on cache {Cache} ({ExceptionType}); the request bypasses the cache. Suppressed since last log: {Suppressed}")]
    public static partial void ScopeResolverFailed(ILogger logger, string cache, string exceptionType, int suppressed);

    [LoggerMessage(EventId = 2006, EventName = "CacheStageTimedOut", Level = LogLevel.Warning, Message = "Semdis cache stage {Stage} timed out after {TimeoutMs} ms on cache {Cache}; the provider is called without cache work. Suppressed since last log: {Suppressed}")]
    public static partial void CacheStageTimedOut(ILogger logger, string cache, string stage, double timeoutMs, int suppressed);

    [LoggerMessage(EventId = 2007, EventName = "CacheStageFailed", Level = LogLevel.Warning, Message = "Semdis cache stage {Stage} failed on cache {Cache} ({ExceptionType}); the provider is called without cache work. Suppressed since last log: {Suppressed}")]
    public static partial void CacheStageFailed(ILogger logger, string cache, string stage, string exceptionType, int suppressed);

    [LoggerMessage(EventId = 2008, EventName = "SlowSyncLookup", Level = LogLevel.Warning, Message = "Semdis synchronous stage {Stage} on cache {Cache} took {ElapsedMs} ms against a deadline of {DeadlineMs} ms; its result was discarded. Suppressed since last log: {Suppressed}")]
    public static partial void SlowSyncLookup(ILogger logger, string cache, string stage, double elapsedMs, double deadlineMs, int suppressed);

    [LoggerMessage(EventId = 2009, EventName = "AdmissionSkipped", Level = LogLevel.Debug, Message = "Semdis did not admit a response on cache {Cache}: {Result} ({Code})")]
    public static partial void AdmissionSkipped(ILogger logger, string cache, string result, string code);

    [LoggerMessage(EventId = 2010, EventName = "OptionsReloadRejected", Level = LogLevel.Warning, Message = "Semdis chat options reload of cache {Cache} was rejected (failure {FailureCount}); the last good options stay in force")]
    public static partial void OptionsReloadRejected(ILogger logger, string cache, int failureCount);

    [LoggerMessage(EventId = 2011, EventName = "ObserverFailed", Level = LogLevel.Warning, Message = "Semdis outcome observer {ObserverType} failed on cache {Cache} ({ExceptionType}). Suppressed since last log: {Suppressed}")]
    public static partial void ObserverFailed(ILogger logger, string cache, string observerType, string exceptionType, int suppressed);

    [LoggerMessage(EventId = 2012, EventName = "FailureDetail", Level = LogLevel.Debug, Message = "Semdis failure detail")]
    public static partial void FailureDetail(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2013, EventName = "QuestionCaptured", Level = LogLevel.Debug, Message = "Semdis captured question on cache {Cache}: {Text}")]
    public static partial void QuestionCaptured(ILogger logger, string cache, string text);

    [LoggerMessage(EventId = 2014, EventName = "ChatClientStarted", Level = LogLevel.Information, Message = "Semdis chat middleware started on cache {Cache}: mode {Mode}, probe {ProbeStrategy}")]
    public static partial void ChatClientStarted(ILogger logger, string cache, string mode, string probeStrategy);

    [LoggerMessage(EventId = 2015, EventName = "EngineAccessUnavailable", Level = LogLevel.Warning, Message = "Semdis cache {Cache} does not implement ISemdisCacheEngine: the chat middleware uses a degraded path (one combined lookup deadline, the question is embedded twice on admission)")]
    public static partial void EngineAccessUnavailable(ILogger logger, string cache);

    [LoggerMessage(EventId = 2016, EventName = "ProviderUnknown", Level = LogLevel.Warning, Message = "Semdis chat requests on cache {Cache} are bypassed because the inner client reports no provider or model identity. Set ChatOptions.ModelId or SemdisChatOptions.ProviderIdentityOverride")]
    public static partial void ProviderUnknown(ILogger logger, string cache);
}
