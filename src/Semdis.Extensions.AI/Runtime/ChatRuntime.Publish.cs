using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Observation;
using Semdis.Extensions.AI.Telemetry;

namespace Semdis.Extensions.AI.Runtime;

public partial class ChatRuntime
{
    private static readonly CompositeFormat s_unknownOptionsRemedy = CompositeFormat.Parse(ChatConstants.Logging.Remedies.UnknownOptions);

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

        if (o.NearMissSimilarity is { } nearMiss)
        {
            SemdisChatTelemetry.NearMissSimilarity.Record(nearMiss, CacheTag);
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

        if (o.Kind is ChatOutcomeKind.ServedExact or ChatOutcomeKind.ServedSemantic && o.MatchedUsage is { } saved)
        {
            CountSaved(o, ChatConstants.Telemetry.Values.TokenInput, saved.InputTokens);
            CountSaved(o, ChatConstants.Telemetry.Values.TokenOutput, saved.OutputTokens);
        }

        if (providerError is not null && o.ProviderResult == ChatProviderResult.Failed)
        {
            SemdisChatTelemetry.ProviderErrors.Add(1, CacheTag, new KeyValuePair<string, object?>(ChatTags.ErrorType, providerError.GetType().Name));
        }
    }

    // A counter only goes up, whatever a store of the application returns.
    private void CountSaved(ChatCacheOutcome o, string type, long? tokens)
    {
        if (tokens > 0)
        {
            SemdisChatTelemetry.SavedTokens.Add(tokens.Value, CacheTag, new KeyValuePair<string, object?>(ChatTags.TokenType, type), new KeyValuePair<string, object?>(ChatTags.Match, ChatTags.MatchName(o.Kind)), new KeyValuePair<string, object?>(ChatTags.RequestModel, o.ModelId));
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

        WarnNothingCached(prepared, o.BypassReason?.Code, o.AdmissionCode);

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
    }

    // Only reasons that come from the setup, and so tend to hold for every request. Bypassing tools or a second turn is by design and stays at debug level.
    private void WarnNothingCached(PreparedChatRequest prepared, string? bypass, string? admission)
    {
        string? remedy = bypass switch
        {
            ChatConstants.Codes.Bypass.TemperatureUnset => ChatConstants.Logging.Remedies.TemperatureUnset,
            ChatConstants.Codes.Bypass.ScopeUnresolved => ChatConstants.Logging.Remedies.ScopeUnresolved,
            ChatConstants.Codes.Bypass.QuestionNotSelected => ChatConstants.Logging.Remedies.QuestionNotSelected,
            ChatConstants.Codes.Bypass.UnknownOptions or ChatConstants.Codes.Bypass.UnknownProperties => ChatConstants.Logging.Remedies.UnknownFields,
            null when string.Equals(admission, ChatConstants.Codes.Admission.ConversationId, StringComparison.Ordinal) => ChatConstants.Logging.Remedies.ConversationId,
            _ => null,
        };
        string? code = bypass ?? admission;
        if (remedy is not null && Throttle.TryAcquire(CacheName + ChatConstants.Logging.ThrottleKeys.NothingCachedSegment + code, TimeSpan.MaxValue, out _))
        {
            SemdisChatLog.NothingCached(Log, CacheName, code!, NamingRefusedOptions(prepared, code!) ?? remedy);
        }
    }

    // A custom rule or policy may report unknown_options without names; the general remedy covers it.
    private static string? NamingRefusedOptions(PreparedChatRequest prepared, string code) =>
        string.Equals(code, ChatConstants.Codes.Bypass.UnknownOptions, StringComparison.Ordinal) && prepared.View is { RefusedOptions: { } names, Options: { } options }
            ? string.Format(CultureInfo.InvariantCulture, s_unknownOptionsRemedy, options.GetType().FullName, string.Join(ChatConstants.Logging.Remedies.PropertySeparator, names))
            : null;
}
