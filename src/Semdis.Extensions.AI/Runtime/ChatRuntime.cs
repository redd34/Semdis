using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Semdis.Abstractions.Interfaces;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Fingerprinting;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;
using Semdis.Extensions.AI.Telemetry;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>The singleton-safe state of one <see cref="SemdisChatClient"/>: dependencies, the settings snapshot, the shared preparation and all telemetry. It holds no per-request state.</summary>
public partial class ChatRuntime : IChatRuntime
{
    private readonly IDisposable? _subscription;
    private readonly KeyValuePair<string, object?> _cacheTag;
    private readonly ISemdisChatObserver[] _observers;
    private ChatRuntimeSettings _settings;
    private MetadataHolder? _metadata;
    private int _reloadFailures;
    private int _providerUnknownLogged;

    /// <summary>Initializes a new instance of the <see cref="ChatRuntime"/> class.</summary>
    /// <param name="inner">The inner client.</param>
    /// <param name="cache">The cache to measure.</param>
    /// <param name="dependencies">The replaceable parts.</param>
    /// <exception cref="OptionsValidationException">The initial options are invalid.</exception>
    public ChatRuntime(IChatClient inner, ISemdisCache cache, SemdisChatDependencies dependencies)
    {
        Inner = inner;
        Cache = cache;
        Engine = cache as ISemdisCacheEngine;
        Dependencies = dependencies;
        TimeProvider = dependencies.TimeProvider;
        Throttle = new LogThrottle(TimeProvider);
        Log = dependencies.LoggerFactory?.CreateLogger(ChatConstants.Logging.Category) ?? NullLogger.Instance;
        CacheName = cache.Name;
        _cacheTag = new KeyValuePair<string, object?>(ChatTags.CacheName, CacheName);
        _observers = [.. dependencies.Observers];

        // The first snapshot must be valid: a bad configuration fails fast when the pipeline is built.
        SemdisChatOptions first = dependencies.Options.Get(dependencies.OptionsName);
        ValidateOptionsResult result = Validator().Validate(CacheName, first);
        if (result.Failed)
        {
            throw new OptionsValidationException(CacheName, typeof(SemdisChatOptions), result.Failures);
        }

        _settings = BuildSettings(first);
        _subscription = dependencies.Options.OnChange((_, name) =>
        {
            if (string.Equals(name ?? Microsoft.Extensions.Options.Options.DefaultName, dependencies.OptionsName, StringComparison.Ordinal))
            {
                Reload();
            }
        });

        if (Engine is null)
        {
            SemdisChatLog.EngineAccessUnavailable(Log, CacheName);
        }

        if (Log.IsEnabled(LogLevel.Information))
        {
            SemdisChatLog.ChatClientStarted(Log, CacheName, ChatTags.ModeName(_settings.Mode), _settings.Options.ConcurrentProbe && _settings.Mode != SemdisChatMode.Serve ? ChatConstants.Telemetry.Values.ProbeConcurrent : ChatConstants.Telemetry.Values.ProbeSequential);
        }
        SemdisChatTelemetry.Touch();
    }

    /// <inheritdoc/>
    public IChatClient Inner { get; }

    /// <inheritdoc/>
    public ISemdisCache Cache { get; }

    /// <inheritdoc/>
    public ISemdisCacheEngine? Engine { get; }

    /// <inheritdoc/>
    public SemdisChatDependencies Dependencies { get; }

    /// <inheritdoc/>
    public TimeProvider TimeProvider { get; }

    /// <inheritdoc/>
    public ILogThrottle Throttle { get; }

    /// <inheritdoc/>
    public ILogger Log { get; }

    /// <inheritdoc/>
    public string CacheName { get; }

    /// <inheritdoc/>
    public KeyValuePair<string, object?> CacheTag => _cacheTag;

    /// <inheritdoc/>
    public IReadOnlyList<ISemdisChatObserver> Observers => _observers;

    /// <inheritdoc/>
    public ChatRuntimeSettings Settings => Volatile.Read(ref _settings);

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the options change subscription.</summary>
    /// <param name="disposing"><see langword="true"/> when called from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _subscription?.Dispose();
        }
    }

    /// <inheritdoc/>
    public ChatClientMetadata? GetMetadata()
    {
        // One reference published with a single volatile write: a reader can never see "resolved" without the value.
        MetadataHolder? holder = Volatile.Read(ref _metadata);
        if (holder is not null)
        {
            return holder.Value;
        }

        ChatClientMetadata? value;
        try
        {
            value = Inner.GetService(typeof(ChatClientMetadata)) as ChatClientMetadata;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            value = null;
        }

        holder = Interlocked.CompareExchange(ref _metadata, new MetadataHolder(value), null) ?? _metadata;
        return holder.Value;
    }

    private sealed class MetadataHolder(ChatClientMetadata? value)
    {
        public ChatClientMetadata? Value { get; } = value;
    }

    /// <inheritdoc/>
    public PreparedChatRequest Prepare(IReadOnlyList<ChatMessage> messages, ChatOptions? options, bool streaming, ChatRuntimeSettings settings)
    {
        ChatRequestView view;
        try
        {
            view = new ChatRequestView(CacheName, messages, options, GetMetadata(), streaming, settings.Options);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            view = new ChatRequestView(CacheName, [], null, null, streaming, settings.Options);
            var failed = new PreparedChatRequest(view, settings, messages) { Bypass = BypassReason.EligibilityError, FallbackStage = ChatConstants.Stages.Eligibility, FallbackReason = ChatConstants.Reasons.Error };
            RecordFallback(failed, ChatConstants.Stages.Eligibility, ChatConstants.Reasons.Error, ex, TimeSpan.Zero);
            return failed;
        }

        var prepared = new PreparedChatRequest(view, settings, messages);
        Range? selected = null;
        try
        {
            // Selected before the rules, so that their length limits are about the text that is matched.
            bool notSelected = false;
            ExceptionDispatchInfo? selectorError = null;
            if (Dependencies.QuestionSelector is { } selector && !string.IsNullOrEmpty(view.Question))
            {
                try
                {
                    selected = selector(view.Question);
                    notSelected = selected is null;
                    if (selected is { } range)
                    {
                        view.SelectQuestion(range);
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    selectorError = ExceptionDispatchInfo.Capture(ex);
                }
            }

            // A rule's reason comes first: it says more about the request than a selector that found no question or failed.
            // Not the length rule: without a selected question it measured the whole message.
            BypassReason? bypass;
            try
            {
                bypass = Dependencies.Eligibility.Evaluate(view, settings.Options);
            }
            finally
            {
                if (Dependencies.QuestionSelector is not null && view.AroundQuestion is null)
                {
                    view.ClearQuestion();
                }
            }

            if (bypass is null || (bypass == BypassReason.QuestionTooLong && (notSelected || selectorError is not null)))
            {
                selectorError?.Throw();
                bypass = notSelected ? BypassReason.QuestionNotSelected : bypass;
            }

            if (bypass is not null)
            {
                prepared.Bypass = bypass;
                return prepared;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            prepared.Bypass = BypassReason.EligibilityError;
            prepared.FallbackStage = ChatConstants.Stages.Eligibility;
            prepared.FallbackReason = ChatConstants.Reasons.Error;
            RecordFallback(prepared, ChatConstants.Stages.Eligibility, ChatConstants.Reasons.Error, ex, TimeSpan.Zero);
            return prepared;
        }

        if (!settings.Options.AllowUnknownProvider && !HasProviderIdentity(view, settings.Options))
        {
            prepared.Bypass = BypassReason.ProviderUnknown;
            if (Interlocked.Exchange(ref _providerUnknownLogged, 1) == 0)
            {
                SemdisChatLog.ProviderUnknown(Log, CacheName);
            }

            return prepared;
        }

        try
        {
            if (Dependencies.Fingerprinter.TryCompute(view, Engine?.Embedder.Identity ?? default, out ChatFingerprint fingerprint)
                && TryAddAroundQuestion(view, ref fingerprint))
            {
                prepared.Fingerprint = fingerprint;
                prepared.ResolverView = Snapshot(view, messages, options, streaming, settings, selected);
                return prepared;
            }

            prepared.Bypass = BypassReason.FingerprintUnavailable;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            prepared.Bypass = BypassReason.FingerprintUnavailable;
            prepared.FallbackStage = ChatConstants.Stages.RequestFingerprint;
            prepared.FallbackReason = ChatConstants.Reasons.Error;
            RecordFallback(prepared, ChatConstants.Stages.RequestFingerprint, ChatConstants.Reasons.Error, ex, TimeSpan.Zero);
        }

        return prepared;
    }

    // Added here and not in the fingerprinter, so that a custom fingerprinter cannot leave the text out. It is added even when both sides are empty:
    // entries stored before a selector was set hold whole prompts, which must not answer a selected question.
    private static bool TryAddAroundQuestion(ChatRequestView view, ref ChatFingerprint fingerprint)
    {
        if (view.AroundQuestion is not { } around)
        {
            return true;
        }

        // A blank fingerprint separates nothing, and the scope refuses it. With a hash behind it, it would no longer look blank.
        if (string.IsNullOrWhiteSpace(fingerprint.Value))
        {
            return false;
        }

        var writer = new CanonicalWriter();
        writer.WriteString(ChatConstants.Fingerprint.Tags.BeforeQuestion, around.Before);
        writer.WriteString(ChatConstants.Fingerprint.Tags.AfterQuestion, around.After);
        WriteParts(view, around.Before.Length, around.After.Length, writer);
        if (writer.Unavailable)
        {
            return false;
        }

        fingerprint = fingerprint with { Value = fingerprint.Value + ChatConstants.Fingerprint.AroundQuestionSeparator + writer.Hash() };
        return true;
    }

    // The provider sees where each part of the message starts, and the joined text does not show it. Positions are counted from the nearest end of the question,
    // so a question of another length keeps them. A question that is split itself is matched as written only: matching ignores extra spaces, which moves the split.
    private static void WriteParts(ChatRequestView view, int before, int after, CanonicalWriter writer)
    {
        int questionEnd = before + view.Question!.Length;
        int position = 0;
        bool split = false;
        foreach (AIContent content in view.Messages[view.QuestionMessageIndex].Contents)
        {
            if (position <= before)
            {
                writer.WriteInt64(ChatConstants.Fingerprint.Tags.PartBeforeQuestion, position);
            }
            else if (position < questionEnd)
            {
                writer.WriteInt64(ChatConstants.Fingerprint.Tags.PartInsideQuestion, position - before);
                split = true;
            }
            else
            {
                writer.WriteInt64(ChatConstants.Fingerprint.Tags.PartAfterQuestion, questionEnd + after - position);
            }

            writer.WriteBool(ChatConstants.Fingerprint.Tags.PartIsText, content is TextContent);
            position += (content as TextContent)?.Text?.Length ?? 0;
        }

        if (split)
        {
            writer.WriteString(ChatConstants.Fingerprint.Tags.SplitQuestion, view.Question);
        }
    }

    // The resolver can run after the request returned: it gets copies, so a caller or downstream middleware that mutates or reuses its objects can never race with it.
    private ChatRequestView Snapshot(ChatRequestView view, IReadOnlyList<ChatMessage> messages, ChatOptions? options, bool streaming, ChatRuntimeSettings settings, Range? selected)
    {
        var copy = new ChatMessage[messages.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            copy[i] = messages[i]?.Clone()!;
        }

        var snapshot = new ChatRequestView(CacheName, copy, options?.Clone(), view.ClientMetadata, streaming, settings.Options);
        if (selected is { } range)
        {
            snapshot.SelectQuestion(range);
        }

        return snapshot;
    }

    /// <inheritdoc/>
    public Activity? StartActivity(PreparedChatRequest prepared)
    {
        if (!SemdisChatTelemetry.ActivitySource.HasListeners())
        {
            return null;
        }

        Activity? previous = Activity.Current;
        // The argument is the span name; it is not meant to be the caller member name.
        // ReSharper disable once ExplicitCallerInfoArgument
        Activity? activity = SemdisChatTelemetry.ActivitySource.StartActivity(ChatConstants.Telemetry.Activities.Chat);
        Activity.Current = previous;
        prepared.Activity = activity;
        return activity;
    }

    /// <inheritdoc/>
    public Activity? StartChild(PreparedChatRequest prepared, string name)
    {
        if (prepared.Activity is not { } parent)
        {
            return null;
        }

        Activity? previous = Activity.Current;
        Activity? child = SemdisChatTelemetry.ActivitySource.StartActivity(name, ActivityKind.Internal, parent.Context);
        Activity.Current = previous;
        return child;
    }

    /// <inheritdoc/>
    public void RecordFallback(PreparedChatRequest prepared, string stage, string reason, Exception? exception, TimeSpan timeout, TimeSpan? elapsed = null)
    {
        try
        {
            SemdisChatTelemetry.Fallbacks.Add(1, _cacheTag, new KeyValuePair<string, object?>(ChatTags.Stage, stage), new KeyValuePair<string, object?>(ChatTags.Reason, reason));
            prepared.Activity?.AddEvent(new ActivityEvent(ChatConstants.Telemetry.Activities.StageFailedEvent, tags: new ActivityTagsCollection { { ChatTags.Stage, stage }, { ChatTags.Reason, reason } }));
            ChatRuntimeSettings settings = prepared.Settings;
            string exceptionType = exception?.GetType().Name ?? ChatConstants.Telemetry.Values.None;
            if (Throttle.TryAcquire(CacheName + ChatConstants.Logging.ThrottleKeys.Separator + stage + ChatConstants.Logging.ThrottleKeys.Separator + reason, settings.Options.LogThrottle, out int suppressed))
            {
                if (string.Equals(stage, ChatConstants.Stages.Scope, StringComparison.Ordinal) && exception is not null)
                {
                    SemdisChatLog.ScopeResolverFailed(Log, CacheName, exceptionType, suppressed);
                }
                else if (elapsed is { } took)
                {
                    SemdisChatLog.SlowSyncLookup(Log, CacheName, stage, took.TotalMilliseconds, timeout.TotalMilliseconds, suppressed);
                }
                else if (string.Equals(reason, ChatConstants.Reasons.Timeout, StringComparison.Ordinal))
                {
                    SemdisChatLog.CacheStageTimedOut(Log, CacheName, stage, timeout.TotalMilliseconds, suppressed);
                }
                else
                {
                    SemdisChatLog.CacheStageFailed(Log, CacheName, stage, exceptionType, suppressed);
                }
            }

            if (exception is not null && settings.Options.CaptureFailureDetail)
            {
                SemdisChatLog.FailureDetail(Log, exception);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.Fail(ex.ToString());
        }
    }

    private static bool HasProviderIdentity(ChatRequestView view, SemdisChatOptions options)
    {
        bool hasModel = !string.IsNullOrWhiteSpace(view.ModelId);
        bool hasProvider = !string.IsNullOrWhiteSpace(options.ProviderIdentityOverride)
            || !string.IsNullOrWhiteSpace(view.ClientMetadata?.ProviderName)
            || view.ClientMetadata?.ProviderUri is not null;
        return hasModel && hasProvider;
    }

    // With engine access the cache's own threshold is known, so a serve threshold below it is refused at start and on reload.
    private SemdisChatOptionsValidator Validator() => Engine is { } engine ? new SemdisChatOptionsValidator(engine.Store.SimilarityThreshold) : new SemdisChatOptionsValidator();

    private ChatRuntimeSettings BuildSettings(SemdisChatOptions options)
    {
        SemdisChatOptions copy = options.Clone();
        foreach (string toggle in copy.Bypass.Disabled())
        {
            SemdisChatLog.BypassToggleDisabled(Log, CacheName, toggle);
        }

        return new ChatRuntimeSettings(copy);
    }

    private void Reload()
    {
        try
        {
            SemdisChatOptions candidate = Dependencies.Options.Get(Dependencies.OptionsName);
            ValidateOptionsResult result = Validator().Validate(CacheName, candidate);
            if (result.Failed)
            {
                RejectReload();
                return;
            }

            ChatRuntimeSettings next = BuildSettings(candidate);
            SemdisChatMode old = Settings.Mode;
            Volatile.Write(ref _settings, next);
            if (old != next.Mode && Log.IsEnabled(LogLevel.Information))
            {
                SemdisChatLog.ModeChanged(Log, CacheName, ChatTags.ModeName(old), ChatTags.ModeName(next.Mode));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine(ex.GetType().Name);
            RejectReload();
        }
    }

    private void RejectReload()
    {
        int count = Interlocked.Increment(ref _reloadFailures);
        SemdisChatTelemetry.ReloadFailures.Add(1, _cacheTag);
        SemdisChatLog.OptionsReloadRejected(Log, CacheName, count);
    }
}
