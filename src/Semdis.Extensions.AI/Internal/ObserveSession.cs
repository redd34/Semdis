using System.Diagnostics;

namespace Semdis;

/// <summary>The per-request state of an observed call: the probe, the provider timing, admission and the one outcome. Owned by a single request.</summary>
internal sealed class ObserveSession(ChatRuntime rt, PreparedChatRequest prepared, CancellationToken cancellationToken)
{
    private const string ObserveTag = "semdis:observe";

    private readonly long _start = rt.TimeProvider.GetTimestamp();
    private CancellationTokenSource? _probeCts;
    private Task<ChatProbe>? _probeTask;
    private ChatProbe? _probe;
    private bool _probeTimedOut;
    private long _providerStart;
    private bool _providerStarted;
    private TimeSpan _providerDuration;
    private ChatAdmissionResult _admission;
    private string? _admissionCode;
    private string? _admissionFallback;
    private bool _emitted;

    public ChatProviderResult ProviderResult { get; private set; }

    public Exception? ProviderError { get; private set; }

    public long? InputTokens { get; set; }

    public long? OutputTokens { get; set; }

    public string? ResponseModelId { get; set; }

    public bool Eligible => prepared.Bypass is null;

    public void StartProbe()
    {
        if (!Eligible)
        {
            return;
        }

        _probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _probeTask = ChatProbeRunner.RunAsync(rt, prepared, _probeCts.Token, cancellationToken, yieldFirst: prepared.Settings.Options.ConcurrentProbe);
        _ = DisposeWhenDoneAsync(_probeTask, _probeCts);
    }

    // The probe never throws, so this only waits; it releases the linked source (and its registration on the caller's token) whenever the probe ends, even if the request abandoned it.
    private static async Task DisposeWhenDoneAsync(Task probe, CancellationTokenSource source)
    {
        try
        {
            await probe.ConfigureAwait(false);
        }
        finally
        {
            source.Dispose();
        }
    }

    /// <summary>Sequential mode: the probe is awaited, under the total budget, before the provider is called.</summary>
    public async ValueTask BeforeProviderAsync()
    {
        if (_probeTask is null || prepared.Settings.Options.ConcurrentProbe)
        {
            return;
        }

        await WaitForProbeAsync(prepared.Settings.Options.Timeouts.TotalPreProviderBudget).ConfigureAwait(false);

        // A caller that cancelled while the probe ran never reaches the provider.
        cancellationToken.ThrowIfCancellationRequested();
    }

    public void ProviderStarting()
    {
        _providerStarted = true;
        _providerStart = rt.TimeProvider.GetTimestamp();
    }

    public void ProviderSucceeded()
    {
        _providerDuration = rt.TimeProvider.GetElapsedTime(_providerStart);
        ProviderResult = ChatProviderResult.Succeeded;
    }

    public void ProviderFailed(Exception exception)
    {
        _providerDuration = rt.TimeProvider.GetElapsedTime(_providerStart);
        ProviderError = exception;
        ProviderResult = exception is OperationCanceledException && cancellationToken.IsCancellationRequested ? ChatProviderResult.Canceled : ChatProviderResult.Failed;
    }

    public bool Emitted => _emitted;

    /// <summary>A streaming consumer stopped before the end, or the call ended without the provider reporting a result.</summary>
    public void ProviderAbandonedIfStarted()
    {
        if (_providerStarted && ProviderResult == ChatProviderResult.NotCalled)
        {
            _providerDuration = rt.TimeProvider.GetElapsedTime(_providerStart);
            ProviderResult = ChatProviderResult.Abandoned;
        }
    }

    /// <summary>Concurrent mode: after the provider returned, wait a bounded time for the probe.</summary>
    public async ValueTask AfterProviderAsync()
    {
        if (_probeTask is null || _probe is not null || _probeTimedOut)
        {
            return;
        }

        await WaitForProbeAsync(prepared.Settings.Options.Timeouts.MaxPostProviderWait).ConfigureAwait(false);
    }

    /// <summary>Admission: only a would-miss with a vector, a live observe mode and an accepting policy stores anything. The fresh response is never stored for a would-hit.</summary>
    public async ValueTask AdmitAsync(ChatAdmissionCandidate candidate, Func<string> text)
    {
        ChatProbe? probe = _probe;
        if (!Eligible)
        {
            return;
        }

        if (probe is null)
        {
            _admission = ChatAdmissionResult.SkippedIncomplete;
            _admissionCode = "probe_incomplete";
            return;
        }

        switch (probe.Kind)
        {
            case ChatOutcomeKind.WouldHitExact:
            case ChatOutcomeKind.WouldHitSemantic:
                _admission = ChatAdmissionResult.SkippedWouldHit;
                return;
            case ChatOutcomeKind.WouldMiss:
                break;
            default:
                return;
        }

        if (probe.Failed || probe.CallerCanceled || (!probe.HasVector && probe.Scoped is null))
        {
            _admission = ChatAdmissionResult.SkippedIncomplete;
            _admissionCode = "probe_incomplete";
            return;
        }

        if (rt.Settings.Mode != SemdisChatMode.Observe)
        {
            _admission = ChatAdmissionResult.SkippedModeChanged;
            return;
        }

        SemdisChatOptions options = prepared.Settings.Options;
        ChatAdmissionDecision decision;
        try
        {
            decision = rt.Dependencies.Admission.Evaluate(candidate, options);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _admission = ChatAdmissionResult.Failed;
            _admissionFallback = "error";
            rt.RecordFallback(prepared, "admission", "error", ex, TimeSpan.Zero);
            return;
        }

        if (!decision.Admit)
        {
            _admission = string.Equals(decision.Code, DefaultChatAdmissionPolicy.TooLargeCode, StringComparison.Ordinal) ? ChatAdmissionResult.RejectedTooLarge : ChatAdmissionResult.RejectedByPolicy;
            _admissionCode = decision.Code;
            return;
        }

        await StoreAsync(probe, text(), options).ConfigureAwait(false);
    }

    /// <summary>Cancels an unfinished probe and, when it already finished, adopts its result. Never waits.</summary>
    public async ValueTask AbandonAsync()
    {
        if (_probeTask is null)
        {
            return;
        }

        if (_probeTask.IsCompleted)
        {
            _probe ??= await _probeTask.ConfigureAwait(false);
        }
        else
        {
            CancelProbe();
        }
    }

    public async ValueTask FailAsync(Exception exception)
    {
        if (_emitted)
        {
            return;
        }

        _ = exception;
        await AbandonAsync().ConfigureAwait(false);
        Emit();
    }

    public void Emit()
    {
        if (_emitted)
        {
            return;
        }

        _emitted = true;
        try
        {
            ChatCacheOutcome outcome = BuildOutcome();
            rt.Publish(prepared, outcome, ProviderError);
        }
        finally
        {
            prepared.Activity?.Dispose();
        }
    }

    private async ValueTask WaitForProbeAsync(TimeSpan wait)
    {
        Task<ChatProbe> task = _probeTask!;
        if (!task.IsCompleted)
        {
            try
            {
                await task.WaitAsync(wait, rt.TimeProvider, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _probeTimedOut = true;
                CancelProbe();
                rt.RecordFallback(prepared, "probe", "timeout", null, wait);
                return;
            }
        }

        _probe = await task.ConfigureAwait(false);
    }

    private void CancelProbe()
    {
        try
        {
            _probeCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already finished and disposed.
        }
    }

    private async ValueTask StoreAsync(ChatProbe probe, string text, SemdisChatOptions options)
    {
        TimeSpan deadline = options.Timeouts.Admission;
        using Activity? activity = ChatRuntime.StartChild(prepared, "semdis.cache.admit");
        var entryOptions = new CacheEntryOptions { ExpectedScopeVersion = probe.Version, TimeToLive = options.EntryTimeToLive, Tags = [ObserveTag] };
        long start = rt.TimeProvider.GetTimestamp();
        try
        {
            if (probe.Scoped is { } scoped)
            {
                using Deadline d = Deadline.Start(rt.TimeProvider, deadline, cancellationToken);

                // The deadline token is only cooperative: race the call against the clock so a cache that ignores it can never hold the caller's response back.
                Task<CacheEntry?> set = scoped.SetAsync(prepared.Question, new CachedResponse(text), entryOptions, d.Token).AsTask();
                CacheEntry? entry;
                try
                {
                    entry = await set.WaitAsync(deadline, rt.TimeProvider, cancellationToken).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    ObserveOrphan(set);
                    throw new OperationCanceledException();
                }

                _admission = entry is null ? ChatAdmissionResult.RejectedByPolicy : ChatAdmissionResult.Stored;
                _admissionCode = entry is null ? "rejected" : null;
            }
            else
            {
                // The store is synchronous: run it off the caller's stack so the deadline can fire even if it blocks.
                ISemdisStore store = rt.Engine!.Store;
                CacheScope cacheScope = probe.CacheScope!;
                string question = prepared.Question;
                ReadOnlyMemory<float> vector = probe.Vector;
                Task<StoreResult> run = Task.Run(() => store.TryStore(cacheScope, question, new CachedResponse(text), vector.Span, entryOptions), CancellationToken.None);
                StoreResult result;
                try
                {
                    result = await run.WaitAsync(deadline, rt.TimeProvider, cancellationToken).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    ObserveOrphan(run);
                    throw new OperationCanceledException();
                }

                _admission = result.Status switch
                {
                    StoreStatus.Stored => ChatAdmissionResult.Stored,
                    StoreStatus.Replaced => ChatAdmissionResult.Replaced,
                    StoreStatus.RejectedTooLarge => ChatAdmissionResult.RejectedTooLarge,
                    StoreStatus.RejectedStaleScope => ChatAdmissionResult.RejectedStaleScope,
                    _ => ChatAdmissionResult.Failed,
                };
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            _admission = ChatAdmissionResult.TimedOut;
            _admissionFallback = "timeout";
            rt.RecordFallback(prepared, "admission", "timeout", ex, deadline);
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _admission = ChatAdmissionResult.Failed;
            _admissionFallback = "error";
            rt.RecordFallback(prepared, "admission", "error", ex, deadline);
            return;
        }

        TimeSpan elapsed = rt.TimeProvider.GetElapsedTime(start);
        if (elapsed > deadline)
        {
            _admission = ChatAdmissionResult.TimedOut;
            _admissionFallback = "timeout";
            rt.RecordFallback(prepared, "admission", "timeout", null, deadline, elapsed);
        }
    }

    // The abandoned store call keeps running on its own; its eventual failure is observed so it never surfaces as an unobserved task exception.
    private static void ObserveOrphan(Task task) => _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private ChatCacheOutcome BuildOutcome()
    {
        SemdisChatOptions options = prepared.Settings.Options;
        ChatOutcomeKind kind;
        BypassReason? bypass = prepared.Bypass;
        string? stage = prepared.FallbackStage;
        string? reason = prepared.FallbackReason;
        CacheMatchKind? match = null;
        float? similarity = null;
        Guid? entryId = null;
        TimeSpan probeDuration = TimeSpan.Zero;

        if (bypass is not null)
        {
            kind = ChatOutcomeKind.Bypassed;
        }
        else if (_probe is { } probe)
        {
            kind = probe.Kind;
            bypass = probe.Bypass;
            stage = probe.FallbackStage;
            reason = probe.FallbackReason;
            match = probe.MatchKind;
            similarity = probe.Similarity;
            entryId = probe.EntryId;
            probeDuration = probe.Duration;
            if (probe.CallerCanceled)
            {
                kind = ChatOutcomeKind.CacheUnavailable;
                stage = "probe";
                reason = "abandoned";
            }
        }
        else
        {
            kind = ChatOutcomeKind.CacheUnavailable;
            stage = "probe";
            reason = _probeTimedOut ? "timeout" : "abandoned";
        }

        if (_admissionFallback is not null && stage is null)
        {
            stage = "admission";
            reason = _admissionFallback;
        }

        TimeSpan total = rt.TimeProvider.GetElapsedTime(_start);
        TimeSpan overhead = total > _providerDuration ? total - _providerDuration : TimeSpan.Zero;
        string? question = options.CaptureText && prepared.View.Question is { } q
            ? (q.Length > options.MaxCapturedChars ? q[..options.MaxCapturedChars] : q)
            : null;

        return new ChatCacheOutcome
        {
            CacheName = rt.CacheName,
            Mode = options.Mode,
            Kind = kind,
            BypassReason = bypass,
            Streaming = prepared.Streaming,
            MatchKind = match,
            Similarity = similarity,
            MatchedEntryId = entryId,
            Admission = _admission,
            AdmissionCode = _admissionCode,
            ProviderResult = ProviderResult,
            FallbackStage = stage,
            FallbackReason = reason,
            ModelId = ResponseModelId ?? prepared.View.ModelId,
            InputTokens = InputTokens,
            OutputTokens = OutputTokens,
            OverheadDuration = overhead,
            ProbeDuration = probeDuration,
            ProviderDuration = _providerDuration,
            Question = question,
        };
    }
}
