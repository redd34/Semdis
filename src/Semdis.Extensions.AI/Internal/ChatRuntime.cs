using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Semdis;

/// <summary>The singleton-safe state of one <see cref="SemdisChatClient"/>: dependencies, the settings snapshot, the shared preparation and all telemetry. It holds no per-request state.</summary>
internal sealed partial class ChatRuntime : IDisposable
{
    private readonly IDisposable? _subscription;
    private readonly KeyValuePair<string, object?> _cacheTag;
    private ChatRuntimeSettings _settings;
    private MetadataHolder? _metadata;
    private int _reloadFailures;
    private int _providerUnknownLogged;

    public ChatRuntime(IChatClient inner, ISemdisCache cache, SemdisChatDependencies dependencies)
    {
        Inner = inner;
        Cache = cache;
        Engine = cache as ISemdisCacheEngine;
        Dependencies = dependencies;
        TimeProvider = dependencies.TimeProvider;
        Throttle = new LogThrottle(TimeProvider);
        Log = dependencies.LoggerFactory?.CreateLogger(SemdisChatLog.Category) ?? NullLogger.Instance;
        CacheName = cache.Name;
        _cacheTag = new KeyValuePair<string, object?>(ChatTags.CacheName, CacheName);
        Observers = [.. dependencies.Observers];

        // The first snapshot must be valid: a bad configuration fails fast when the pipeline is built.
        SemdisChatOptions first = dependencies.Options.Get(dependencies.OptionsName);
        ValidateOptionsResult result = new SemdisChatOptionsValidator().Validate(CacheName, first);
        if (result.Failed)
        {
            throw new OptionsValidationException(CacheName, typeof(SemdisChatOptions), result.Failures);
        }

        _settings = BuildSettings(first);
        _subscription = dependencies.Options.OnChange((_, name) =>
        {
            if (string.Equals(name ?? Options.DefaultName, dependencies.OptionsName, StringComparison.Ordinal))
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
            SemdisChatLog.ChatClientStarted(Log, CacheName, ChatTags.ModeName(_settings.Mode), _settings.Options.ConcurrentProbe ? "concurrent" : "sequential");
        }
        SemdisChatTelemetry.Touch();
    }

    public IChatClient Inner { get; }

    public ISemdisCache Cache { get; }

    public ISemdisCacheEngine? Engine { get; }

    public SemdisChatDependencies Dependencies { get; }

    public TimeProvider TimeProvider { get; }

    public LogThrottle Throttle { get; }

    public ILogger Log { get; }

    public string CacheName { get; }

    public KeyValuePair<string, object?> CacheTag => _cacheTag;

    public ISemdisChatObserver[] Observers { get; }

    public ChatRuntimeSettings Settings => Volatile.Read(ref _settings);

    public void Dispose() => _subscription?.Dispose();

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

        holder = Interlocked.CompareExchange(ref _metadata, new MetadataHolder(value), null) ?? _metadata!;
        return holder.Value;
    }

    private sealed class MetadataHolder(ChatClientMetadata? value)
    {
        public ChatClientMetadata? Value { get; } = value;
    }

    /// <summary>Builds the shared, synchronous preparation of a request: view, eligibility, provider identity and fingerprint. No I/O, never throws.</summary>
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
            var failed = new PreparedChatRequest(view, settings, messages) { Bypass = BypassReason.EligibilityError, FallbackStage = "eligibility", FallbackReason = "error" };
            RecordFallback(failed, "eligibility", "error", ex, TimeSpan.Zero);
            return failed;
        }

        var prepared = new PreparedChatRequest(view, settings, messages);
        try
        {
            if (Dependencies.Eligibility.Evaluate(view, settings.Options) is { } reason)
            {
                prepared.Bypass = reason;
                return prepared;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            prepared.Bypass = BypassReason.EligibilityError;
            prepared.FallbackStage = "eligibility";
            prepared.FallbackReason = "error";
            RecordFallback(prepared, "eligibility", "error", ex, TimeSpan.Zero);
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
            if (Dependencies.Fingerprinter.TryCompute(view, Engine?.Embedder.Identity ?? default, out ChatFingerprint fingerprint))
            {
                prepared.Fingerprint = fingerprint;
                prepared.ResolverView = Snapshot(view, messages, options, streaming, settings);
                return prepared;
            }

            prepared.Bypass = BypassReason.FingerprintUnavailable;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            prepared.Bypass = BypassReason.FingerprintUnavailable;
            prepared.FallbackStage = "fingerprint";
            prepared.FallbackReason = "error";
            RecordFallback(prepared, "fingerprint", "error", ex, TimeSpan.Zero);
        }

        return prepared;
    }

    // The resolver can run after the request returned: it gets copies, so a caller or downstream middleware that mutates or reuses its objects can never race with it.
    private ChatRequestView Snapshot(ChatRequestView view, IReadOnlyList<ChatMessage> messages, ChatOptions? options, bool streaming, ChatRuntimeSettings settings)
    {
        var copy = new ChatMessage[messages.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            copy[i] = messages[i]?.Clone()!;
        }

        return new ChatRequestView(CacheName, copy, options?.Clone(), view.ClientMetadata, streaming, settings.Options);
    }

    public static Activity? StartActivity(PreparedChatRequest prepared)
    {
        if (!SemdisChatTelemetry.ActivitySource.HasListeners())
        {
            return null;
        }

        Activity? previous = Activity.Current;
        Activity? activity = SemdisChatTelemetry.ActivitySource.StartActivity("semdis.chat", ActivityKind.Internal);
        Activity.Current = previous;
        prepared.Activity = activity;
        return activity;
    }

    public static Activity? StartChild(PreparedChatRequest prepared, string name)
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

    /// <summary>Records a cache-side fallback: metric, activity event and a throttled warning. Never throws.</summary>
    public void RecordFallback(PreparedChatRequest prepared, string stage, string reason, Exception? exception, TimeSpan timeout, TimeSpan? elapsed = null)
    {
        try
        {
            SemdisChatTelemetry.Fallbacks.Add(1, _cacheTag, new KeyValuePair<string, object?>(ChatTags.Stage, stage), new KeyValuePair<string, object?>(ChatTags.Reason, reason));
            prepared.Activity?.AddEvent(new ActivityEvent("semdis.stage_failed", tags: new ActivityTagsCollection { { ChatTags.Stage, stage }, { ChatTags.Reason, reason } }));
            ChatRuntimeSettings settings = prepared.Settings;
            string exceptionType = exception?.GetType().Name ?? "none";
            if (Throttle.TryAcquire(CacheName + "|" + stage + "|" + reason, settings.Options.LogThrottle, out int suppressed))
            {
                if (string.Equals(stage, "scope", StringComparison.Ordinal) && exception is not null)
                {
                    SemdisChatLog.ScopeResolverFailed(Log, CacheName, exceptionType, suppressed);
                }
                else if (elapsed is { } took)
                {
                    SemdisChatLog.SlowSyncLookup(Log, CacheName, stage, took.TotalMilliseconds, timeout.TotalMilliseconds, suppressed);
                }
                else if (string.Equals(reason, "timeout", StringComparison.Ordinal))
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
            ValidateOptionsResult result = new SemdisChatOptionsValidator().Validate(CacheName, candidate);
            if (result.Failed)
            {
                RejectReload();
                return;
            }

            ChatRuntimeSettings next = BuildSettings(candidate);
            SemdisChatMode old = Settings.Mode;
            Volatile.Write(ref _settings, next);
            if (old != next.Mode)
            {
                if (Log.IsEnabled(LogLevel.Information))
                {
                    SemdisChatLog.ModeChanged(Log, CacheName, ChatTags.ModeName(old), ChatTags.ModeName(next.Mode));
                }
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
