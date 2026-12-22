using Microsoft.Extensions.Logging;
using Semdis.Extensions.AI.Constants;

namespace Semdis.Extensions.AI.Telemetry;

/// <summary>Source-generated log messages of the chat middleware (category <c>Semdis.Chat</c>, ids 2001-2099 reserved). No question text, tenant, scope, fingerprint or vector is ever logged here.</summary>
internal static partial class SemdisChatLog
{
    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.ChatBypassed, EventName = ChatConstants.Logging.EventNames.ChatBypassed, Level = LogLevel.Debug, Message = ChatConstants.Logging.MessageTemplates.ChatBypassed)]
    public static partial void ChatBypassed(ILogger logger, string cache, string reason);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.ModeChanged, EventName = ChatConstants.Logging.EventNames.ModeChanged, Level = LogLevel.Information, Message = ChatConstants.Logging.MessageTemplates.ModeChanged)]
    public static partial void ModeChanged(ILogger logger, string cache, string oldMode, string newMode);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.BypassToggleDisabled, EventName = ChatConstants.Logging.EventNames.BypassToggleDisabled, Level = LogLevel.Warning, Message = ChatConstants.Logging.MessageTemplates.BypassToggleDisabled)]
    public static partial void BypassToggleDisabled(ILogger logger, string cache, string toggle);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.ChatObserved, EventName = ChatConstants.Logging.EventNames.ChatObserved, Level = LogLevel.Debug, Message = ChatConstants.Logging.MessageTemplates.ChatObserved)]
    public static partial void ChatObserved(ILogger logger, string cache, string kind, string matchKind, float similarity, string admission, bool streaming, double overheadMs, double providerMs);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.ScopeResolverFailed, EventName = ChatConstants.Logging.EventNames.ScopeResolverFailed, Level = LogLevel.Warning, Message = ChatConstants.Logging.MessageTemplates.ScopeResolverFailed)]
    public static partial void ScopeResolverFailed(ILogger logger, string cache, string exceptionType, int suppressed);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.CacheStageTimedOut, EventName = ChatConstants.Logging.EventNames.CacheStageTimedOut, Level = LogLevel.Warning, Message = ChatConstants.Logging.MessageTemplates.CacheStageTimedOut)]
    public static partial void CacheStageTimedOut(ILogger logger, string cache, string stage, double timeoutMs, int suppressed);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.CacheStageFailed, EventName = ChatConstants.Logging.EventNames.CacheStageFailed, Level = LogLevel.Warning, Message = ChatConstants.Logging.MessageTemplates.CacheStageFailed)]
    public static partial void CacheStageFailed(ILogger logger, string cache, string stage, string exceptionType, int suppressed);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.SlowSyncLookup, EventName = ChatConstants.Logging.EventNames.SlowSyncLookup, Level = LogLevel.Warning, Message = ChatConstants.Logging.MessageTemplates.SlowSyncLookup)]
    public static partial void SlowSyncLookup(ILogger logger, string cache, string stage, double elapsedMs, double deadlineMs, int suppressed);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.AdmissionSkipped, EventName = ChatConstants.Logging.EventNames.AdmissionSkipped, Level = LogLevel.Debug, Message = ChatConstants.Logging.MessageTemplates.AdmissionSkipped)]
    public static partial void AdmissionSkipped(ILogger logger, string cache, string result, string code);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.OptionsReloadRejected, EventName = ChatConstants.Logging.EventNames.OptionsReloadRejected, Level = LogLevel.Warning, Message = ChatConstants.Logging.MessageTemplates.OptionsReloadRejected)]
    public static partial void OptionsReloadRejected(ILogger logger, string cache, int failureCount);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.ObserverFailed, EventName = ChatConstants.Logging.EventNames.ObserverFailed, Level = LogLevel.Warning, Message = ChatConstants.Logging.MessageTemplates.ObserverFailed)]
    public static partial void ObserverFailed(ILogger logger, string cache, string observerType, string exceptionType, int suppressed);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.FailureDetail, EventName = ChatConstants.Logging.EventNames.FailureDetail, Level = LogLevel.Debug, Message = ChatConstants.Logging.MessageTemplates.FailureDetail)]
    public static partial void FailureDetail(ILogger logger, Exception exception);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.QuestionCaptured, EventName = ChatConstants.Logging.EventNames.QuestionCaptured, Level = LogLevel.Debug, Message = ChatConstants.Logging.MessageTemplates.QuestionCaptured)]
    public static partial void QuestionCaptured(ILogger logger, string cache, string text);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.ChatClientStarted, EventName = ChatConstants.Logging.EventNames.ChatClientStarted, Level = LogLevel.Information, Message = ChatConstants.Logging.MessageTemplates.ChatClientStarted)]
    public static partial void ChatClientStarted(ILogger logger, string cache, string mode, string probeStrategy);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.EngineAccessUnavailable, EventName = ChatConstants.Logging.EventNames.EngineAccessUnavailable, Level = LogLevel.Warning, Message = ChatConstants.Logging.MessageTemplates.EngineAccessUnavailable)]
    public static partial void EngineAccessUnavailable(ILogger logger, string cache);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.ProviderUnknown, EventName = ChatConstants.Logging.EventNames.ProviderUnknown, Level = LogLevel.Warning, Message = ChatConstants.Logging.MessageTemplates.ProviderUnknown)]
    public static partial void ProviderUnknown(ILogger logger, string cache);

    [LoggerMessage(EventId = ChatConstants.Logging.EventIds.NothingCached, EventName = ChatConstants.Logging.EventNames.NothingCached, Level = LogLevel.Warning, Message = ChatConstants.Logging.MessageTemplates.NothingCached)]
    public static partial void NothingCached(ILogger logger, string cache, string reason, string remedy);
}
