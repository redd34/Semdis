using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Observation;
using Semdis.Extensions.AI.Telemetry;

namespace Semdis.Extensions.AI.Runtime;

public partial class ChatRuntime
{
    /// <inheritdoc/>
    public void Publish(PreparedChatRequest prepared, ChatCacheOutcome outcome, Exception? providerError)
    {
        Guard(() => PublishMetrics(outcome, providerError));
        Guard(() => PublishActivity(prepared, outcome, providerError));
        Guard(() => PublishLogs(prepared, outcome));
        foreach (ISemdisChatObserver observer in _observers)
        {
            try
            {
                observer.OnOutcome(in outcome);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Guard(() => ObserverFailed(prepared, observer, ex));
            }
        }
    }

    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.Fail(ex.ToString());
        }
    }

    private void ObserverFailed(PreparedChatRequest prepared, ISemdisChatObserver observer, Exception ex)
    {
        SemdisChatTelemetry.ObserverErrors.Add(1, CacheTag);
        string typeName = observer.GetType().Name;
        if (Throttle.TryAcquire(CacheName + ChatConstants.Logging.ThrottleKeys.ObserverSegment + typeName, prepared.Settings.Options.LogThrottle, out int suppressed))
        {
            SemdisChatLog.ObserverFailed(Log, CacheName, typeName, ex.GetType().Name, suppressed);
        }

        if (prepared.Settings.Options.CaptureFailureDetail)
        {
            SemdisChatLog.FailureDetail(Log, ex);
        }
    }

    private void PublishMetrics(ChatCacheOutcome o, Exception? providerError)
    {
        string outcome = ChatTags.OutcomeName(o.Kind);
        string mode = ChatTags.ModeName(o.Mode);
        object streaming = ChatTags.Box(o.Streaming);
        var tags = new TagList
        {
            CacheTag,
            { ChatTags.Mode, mode },
            { ChatTags.Outcome, outcome },
            { ChatTags.Match, ChatTags.MatchName(o.Kind) },
            { ChatTags.Streaming, streaming },
        };
        if (o.BypassReason is { } reason)
        {
            tags.Add(ChatTags.BypassReason, reason.Code);
        }

        SemdisChatTelemetry.Requests.Add(1, tags);
        SemdisChatTelemetry.OverheadDuration.Record(o.OverheadDuration.TotalSeconds, CacheTag, new KeyValuePair<string, object?>(ChatTags.Mode, mode), new KeyValuePair<string, object?>(ChatTags.Streaming, streaming));
        if (o.ProviderResult != ChatProviderResult.NotCalled)
        {
            SemdisChatTelemetry.ProviderDuration.Record(o.ProviderDuration.TotalSeconds, CacheTag, new KeyValuePair<string, object?>(ChatTags.Outcome, outcome), new KeyValuePair<string, object?>(ChatTags.Streaming, streaming));
        }

        if (o.Kind is ChatOutcomeKind.WouldHitSemantic or ChatOutcomeKind.ServedSemantic && o.Similarity is { } similarity)
        {
            SemdisChatTelemetry.Similarity.Record(similarity, CacheTag);
        }

        if (o.Admission != ChatAdmissionResult.NotApplicable)
        {
            SemdisChatTelemetry.Admissions.Add(1, CacheTag, new KeyValuePair<string, object?>(ChatTags.AdmissionResult, ChatTags.AdmissionName(o.Admission)));
        }

        if (o.InputTokens is { } input)
        {
            SemdisChatTelemetry.Tokens.Add(input, CacheTag, new KeyValuePair<string, object?>(ChatTags.TokenType, ChatConstants.Telemetry.Values.TokenInput), new KeyValuePair<string, object?>(ChatTags.Outcome, outcome), new KeyValuePair<string, object?>(ChatTags.RequestModel, o.ModelId));
        }

        if (o.OutputTokens is { } output)
        {
            SemdisChatTelemetry.Tokens.Add(output, CacheTag, new KeyValuePair<string, object?>(ChatTags.TokenType, ChatConstants.Telemetry.Values.TokenOutput), new KeyValuePair<string, object?>(ChatTags.Outcome, outcome), new KeyValuePair<string, object?>(ChatTags.RequestModel, o.ModelId));
        }

        if (providerError is not null && o.ProviderResult == ChatProviderResult.Failed)
        {
            SemdisChatTelemetry.ProviderErrors.Add(1, CacheTag, new KeyValuePair<string, object?>(ChatTags.ErrorType, providerError.GetType().Name));
        }
    }

    private static void PublishActivity(PreparedChatRequest prepared, ChatCacheOutcome o, Exception? providerError)
    {
        if (prepared.Activity is not { } activity)
        {
            return;
        }

        activity.SetTag(ChatTags.CacheName, o.CacheName);
        activity.SetTag(ChatTags.Mode, ChatTags.ModeName(o.Mode));
        activity.SetTag(ChatTags.Outcome, ChatTags.OutcomeName(o.Kind));
        activity.SetTag(ChatTags.Match, ChatTags.MatchName(o.Kind));
        activity.SetTag(ChatTags.Streaming, o.Streaming);
        activity.SetTag(ChatTags.AdmissionResult, ChatTags.AdmissionName(o.Admission));
        if (o.Similarity is { } similarity)
        {
            activity.SetTag(ChatTags.Similarity, similarity);
        }

        if (o.BypassReason is { } reason)
        {
            activity.SetTag(ChatTags.BypassReason, reason.Code);
        }

        if (o.FallbackStage is not null)
        {
            activity.SetTag(ChatTags.FallbackStage, o.FallbackStage);
            activity.SetTag(ChatTags.FallbackReason, o.FallbackReason);
        }

        if (o.Question is not null)
        {
            activity.SetTag(ChatTags.Question, o.Question);
        }

        if (providerError is not null && o.ProviderResult == ChatProviderResult.Failed)
        {
            activity.SetTag(ChatTags.ErrorType, providerError.GetType().Name);
        }
    }

    private void PublishLogs(PreparedChatRequest prepared, ChatCacheOutcome o)
    {
        if (o.BypassReason is { } reason)
        {
            SemdisChatLog.ChatBypassed(Log, CacheName, reason.Code);
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            SemdisChatLog.ChatObserved(Log, CacheName, ChatTags.OutcomeName(o.Kind), ChatTags.MatchName(o.Kind), o.Similarity ?? 0f, ChatTags.AdmissionName(o.Admission), o.Streaming, o.OverheadDuration.TotalMilliseconds, o.ProviderDuration.TotalMilliseconds);
        }

        if (Log.IsEnabled(LogLevel.Debug) && o.Admission is not (ChatAdmissionResult.NotApplicable or ChatAdmissionResult.Stored or ChatAdmissionResult.Replaced))
        {
            SemdisChatLog.AdmissionSkipped(Log, CacheName, ChatTags.AdmissionName(o.Admission), o.AdmissionCode ?? ChatConstants.Telemetry.Values.None);
        }

        if (o.Question is not null)
        {
            SemdisChatLog.QuestionCaptured(Log, CacheName, o.Question);
        }

        _ = prepared;
    }
}
