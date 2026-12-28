using System.Diagnostics;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Extensions.AI.Admission;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Observation;
using Semdis.Extensions.AI.Options;
using Semdis.Resilience;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>The per-request state of an observed call: the probe, the provider timing, admission and the one outcome. Owned by a single request.</summary>
/// <param name="rt">The runtime.</param>
/// <param name="prepared">The prepared request.</param>
/// <param name="cancellationToken">The caller's token.</param>
public partial class ObserveSession(IChatRuntime rt, PreparedChatRequest prepared, CancellationToken cancellationToken) : IObserveSession
{
    private readonly long _start = rt.TimeProvider.GetTimestamp();
    private ExecutionContext? _requestFlow;
    private CancellationTokenSource? _probeCts;
    private Task<ChatProbe>? _probeTask;
    private ChatProbe? _probe;
    private bool _probeTimedOut;
    private long _probeEnd;
    private long _providerStart;
    private bool _providerStarted;
    private TimeSpan _providerDuration;
    private ChatAdmissionResult _admission;
    private string? _admissionCode;
    private string? _admissionFallback;
    private Guid? _storedEntryId;
    private string? _reviewAnswer;
    private bool _emitted;
    private bool _served;
    private string? _rejectionCode;
    private string? _rejectionFallback;
    private string? _rejectionStage;

    /// <inheritdoc/>
    public ChatProviderResult ProviderResult { get; private set; }

    /// <inheritdoc/>
    public Exception? ProviderError { get; private set; }

    /// <inheritdoc/>
    public long? InputTokens { get; set; }

    /// <inheritdoc/>
    public long? OutputTokens { get; set; }

    /// <inheritdoc/>
    public string? ResponseModelId { get; set; }

    /// <inheritdoc/>
    public bool Eligible => prepared.Bypass is null;

    /// <inheritdoc/>
    public ChatProbe? Probe => _probe;

    /// <inheritdoc/>
    public void StartProbe()
    {
        if (!Eligible)
        {
            return;
        }

        _requestFlow = ExecutionContext.Capture();
        _probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken probeToken = _probeCts.Token;

        // Always on the thread pool, never on the caller's stack (or a captured synchronization context): a resolver, store or embedder that blocks
        // synchronously can then never hold the caller longer than the bounded wait, in any mode.
        _probeTask = Task.Run(() => RunProbeAsync(probeToken), CancellationToken.None);
        _ = DisposeWhenDoneAsync(_probeTask, _probeCts);
    }

    // A replaced runner that throws, or returns no probe, breaks its contract: that is a probe failure, never a failed request.
    private async Task<ChatProbe> RunProbeAsync(CancellationToken probeToken)
    {
        ChatProbe probe;
        try
        {
            probe = await rt.Dependencies.ProbeRunner.RunAsync(rt, prepared, probeToken, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException(ChatConstants.Messages.ProbeRunnerReturnedNull);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            probe = new ChatProbe { FallbackStage = ChatConstants.Stages.Probe, FallbackReason = ChatConstants.Reasons.Error };
            rt.RecordFallback(prepared, ChatConstants.Stages.Probe, ChatConstants.Reasons.Error, ex, TimeSpan.Zero);
        }

        _probeEnd = rt.TimeProvider.GetTimestamp();
        return probe;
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

    /// <inheritdoc/>
    public async ValueTask BeforeProviderAsync()
    {
        // A finished or timed-out probe (serve mode already waited for it) is never waited for twice, so the budget is paid once.
        if (_probeTask is null || prepared.Settings.Options.ConcurrentProbe || _probe is not null || _probeTimedOut)
        {
            return;
        }

        await WaitForProbeAsync(preProvider: true).ConfigureAwait(false);

        // A caller that cancelled while the probe ran never reaches the provider.
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <inheritdoc/>
    public async ValueTask<ChatProbe?> AwaitProbeAsync()
    {
        if (_probeTask is null)
        {
            return null;
        }

        if (_probe is null && !_probeTimedOut)
        {
            await WaitForProbeAsync(preProvider: true).ConfigureAwait(false);
        }

        // A caller that cancelled while the probe ran never reaches the cache answer or the provider.
        cancellationToken.ThrowIfCancellationRequested();
        return _probe;
    }

    /// <inheritdoc/>
    public TimeSpan RemainingPreProviderBudget()
    {
        TimeSpan left = prepared.Settings.Options.Timeouts.TotalPreProviderBudget - rt.TimeProvider.GetElapsedTime(_start);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <inheritdoc/>
    public void MarkServed() => _served = true;

    /// <inheritdoc/>
    public void MarkHitRejected(string code, string? fallbackReason, string? fallbackStage = null)
    {
        _rejectionCode = code;
        _rejectionFallback = fallbackReason;
        _rejectionStage = fallbackStage;
    }

    /// <inheritdoc/>
    public void AdmissionFailed(Exception exception)
    {
        _admission = ChatAdmissionResult.Failed;
        _admissionFallback = ChatConstants.Reasons.Error;
        rt.RecordFallback(prepared, ChatConstants.Stages.Admission, ChatConstants.Reasons.Error, exception, TimeSpan.Zero);
    }

    /// <inheritdoc/>
    public void ProviderStarting()
    {
        _providerStarted = true;
        _providerStart = rt.TimeProvider.GetTimestamp();
    }

    /// <inheritdoc/>
    public void ProviderSucceeded()
    {
        _providerDuration = rt.TimeProvider.GetElapsedTime(_providerStart);
        ProviderResult = ChatProviderResult.Succeeded;
    }

    /// <inheritdoc/>
    public void ProviderFailed(Exception exception)
    {
        _providerDuration = rt.TimeProvider.GetElapsedTime(_providerStart);
        ProviderError = exception;
        ProviderResult = exception is OperationCanceledException && cancellationToken.IsCancellationRequested ? ChatProviderResult.Canceled : ChatProviderResult.Failed;
    }

    /// <inheritdoc/>
    public bool Emitted => _emitted;

    /// <inheritdoc/>
    public void ProviderAbandonedIfStarted()
    {
        if (_providerStarted && ProviderResult == ChatProviderResult.NotCalled)
        {
            _providerDuration = rt.TimeProvider.GetElapsedTime(_providerStart);
            ProviderResult = ChatProviderResult.Abandoned;
        }
    }

    /// <inheritdoc/>
    public async ValueTask AfterProviderAsync()
    {
        if (_probeTask is null || _probe is not null || _probeTimedOut)
        {
            return;
        }

        await WaitForProbeAsync(preProvider: false).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask AdmitAsync(ChatAdmissionCandidate candidate, Func<CachedResponse> answer)
    {
        ChatProbe? probe = _probe;
        if (!Eligible)
        {
            return;
        }

        if (probe is null)
        {
            _admission = ChatAdmissionResult.SkippedIncomplete;
            _admissionCode = ChatConstants.Codes.Admission.ProbeIncomplete;
            return;
        }

        switch (probe.Kind)
        {
            // Refused by a decision, so it is the same as not found: without an entry of its own, this question would pay for a refused hit every time.
            // After a failure (a slow or broken verifier) nothing was decided, so nothing is stored.
            case ChatOutcomeKind.WouldHitSemantic when _rejectionCode is not null && _rejectionFallback is null:
                break;

            // The answer to this very question. If it lost its sources, or is too old, it is not served again, so the new answer takes its place.
            // One that the verifier refused stays: one verdict is not enough to replace an answer that may be good.
            case ChatOutcomeKind.WouldHitExact
                when _rejectionCode is ChatConstants.Codes.Serve.SourcesMissing or ChatConstants.Codes.Serve.TooOld or ChatConstants.Codes.Serve.AgeUnknown:
                break;
            case ChatOutcomeKind.WouldHitExact:
            case ChatOutcomeKind.WouldHitSemantic:
                KeepForReview(probe, candidate, answer);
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
            _admissionCode = ChatConstants.Codes.Admission.ProbeIncomplete;
            return;
        }

        if (rt.Settings.Mode == SemdisChatMode.Bypass)
        {
            _admission = ChatAdmissionResult.SkippedModeChanged;
            return;
        }

        SemdisChatOptions options = prepared.Settings.Options;
        ChatAdmissionDecision decision;
        CachedResponse? response = null;
        try
        {
            decision = rt.Dependencies.Admission.Evaluate(candidate, options);
            if (decision.Admit)
            {
                response = answer();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AdmissionFailed(ex);
            return;
        }

        if (!decision.Admit)
        {
            _admission = string.Equals(decision.Code, DefaultChatAdmissionPolicy.TooLargeCode, StringComparison.Ordinal) ? ChatAdmissionResult.RejectedTooLarge : ChatAdmissionResult.RejectedByPolicy;
            _admissionCode = decision.Code;
            return;
        }

        await StoreAsync(probe, response!, options).ConfigureAwait(false);
    }

    // The fresh answer of a would-be hit, when it is a complete one that could have been stored. Serve mode gives none: a served hit has no fresh answer,
    // and the refused ones alone are not a fair sample. A failure here only means that there is no sample.
    private void KeepForReview(ChatProbe probe, ChatAdmissionCandidate candidate, Func<CachedResponse> answer)
    {
        SemdisChatOptions options = prepared.Settings.Options;
        if (!options.CaptureReviewSamples || prepared.Settings.Mode != SemdisChatMode.Observe || probe is not { Kind: ChatOutcomeKind.WouldHitSemantic, Entry.Response.HasAnswer: true })
        {
            return;
        }

        try
        {
            if (rt.Dependencies.Admission.Evaluate(candidate, options).Admit)
            {
                _reviewAnswer = answer().Text;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            rt.RecordFallback(prepared, ChatConstants.Stages.Admission, ChatConstants.Reasons.Error, ex, TimeSpan.Zero);
        }
    }

    /// <inheritdoc/>
    public async ValueTask AbandonAsync()
    {
        // A probe that timed out (or finished after the budget) was discarded and its fallback recorded: it is never adopted later.
        if (_probeTask is null || _probeTimedOut)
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

    /// <inheritdoc/>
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

    /// <inheritdoc/>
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

    // Before the provider the wait is what is left of the budget, counted from the start of the request, so the budget bounds the whole pre-provider delay
    // however late this wait begins. A probe that finished after the budget is discarded, like a late synchronous lookup.
    private async ValueTask WaitForProbeAsync(bool preProvider)
    {
        SemdisChatTimeouts timeouts = prepared.Settings.Options.Timeouts;
        TimeSpan limit = preProvider ? timeouts.TotalPreProviderBudget : timeouts.MaxPostProviderWait;
        TimeSpan wait = preProvider ? RemainingPreProviderBudget() : limit;
        Task<ChatProbe> task = _probeTask!;
        if (!task.IsCompleted)
        {
            try
            {
                await task.WaitAsync(wait, rt.TimeProvider, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                ProbeTimedOut(limit);
                return;
            }
        }

        ChatProbe probe = await task.ConfigureAwait(false);
        if (preProvider && rt.TimeProvider.GetElapsedTime(_start, _probeEnd) >= limit)
        {
            ProbeTimedOut(limit);
            return;
        }

        _probe = probe;
    }

    private void ProbeTimedOut(TimeSpan limit)
    {
        _probeTimedOut = true;
        CancelProbe();
        rt.RecordFallback(prepared, ChatConstants.Stages.Probe, ChatConstants.Reasons.Timeout, null, limit);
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

    private async ValueTask StoreAsync(ChatProbe probe, CachedResponse response, SemdisChatOptions options)
    {
        TimeSpan deadline = options.Timeouts.Admission;
        using Activity? activity = rt.StartChild(prepared, ChatConstants.Telemetry.Activities.CacheAdmit);
        long start = rt.TimeProvider.GetTimestamp();
        try
        {
            // The application's sources and the write share the one deadline.
            if (rt.Dependencies.SourceProvider is { } provider && rt.Engine is { KeepsSources: true })
            {
                response = await WithOwnSourcesAsync(provider, response, start, deadline).ConfigureAwait(false);
                if (rt.Settings.Mode == SemdisChatMode.Bypass)
                {
                    _admission = ChatAdmissionResult.SkippedModeChanged; // while the provider ran
                    return;
                }
            }

            string mode = prepared.Settings.Mode == SemdisChatMode.Serve ? ChatConstants.Cache.ServeTag : ChatConstants.Cache.ObserveTag;
            var entryOptions = new CacheEntryOptions
            {
                ExpectedScopeVersion = probe.Version,
                TimeToLive = options.EntryTimeToLive,
                Tags = response.Sources.Count > 0 ? [mode, ChatConstants.Cache.SourcesTag] : [mode],
            };
            TimeSpan left = Left(start, deadline);
            if (probe.Scoped is { } scoped)
            {
                Deadline d = Deadline.Start(rt.TimeProvider, left, CancellationToken.None);
                CancellationToken token = d.Token;
                CallDeadline announced = d.Announce(rt.TimeProvider, left);
                string question = prepared.Question;

                // The deadline token is only cooperative: run the call off the caller's stack and race it against the clock, so a cache that blocks or ignores
                // the token can never hold the caller's response back. The token is never linked to the caller's: a call that never returns would keep that
                // link on a long-lived caller token. A caller cancellation ends the wait, and ReleaseAfter then cancels the token.
                Task<CacheEntry?> set = Task.Run(() => scoped.SetAsync(question, response, entryOptions, token).AsTask(), CancellationToken.None);
                CacheEntry? entry;
                try
                {
                    entry = await set.WaitAsync(Left(start, deadline), rt.TimeProvider, cancellationToken).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    announced.MarkPassed();
                    throw new OperationCanceledException();
                }
                finally
                {
                    // Cancels and releases the token only once the abandoned call can no longer see it, and observes its fault.
                    d.ReleaseAfter(set);
                }

                _storedEntryId = entry?.Id;
                _admission = entry is null ? ChatAdmissionResult.RejectedByPolicy : ChatAdmissionResult.Stored;
                _admissionCode = entry is null ? ChatConstants.Codes.Admission.Rejected : null;
            }
            else
            {
                // A store may block (the in-memory one completes synchronously): run it off the caller's stack so the deadline can fire even if it blocks.
                // The store gets the deadline token too, so a database write abandoned at the deadline is told to stop. As above, the token is not linked
                // to the caller's.
                ISemdisStore store = rt.Engine!.Store;
                CacheScope cacheScope = probe.CacheScope!;
                string question = prepared.Question;
                ReadOnlyMemory<float> vector = probe.Vector;
                Deadline d = Deadline.Start(rt.TimeProvider, left, CancellationToken.None);
                CancellationToken token = d.Token;
                CallDeadline announced = d.Announce(rt.TimeProvider, left);
                Task<StoreResult> run = Task.Run(() => store.TryStoreAsync(cacheScope, question, response, vector, entryOptions, token).AsTask(), CancellationToken.None);
                StoreResult result;
                try
                {
                    result = await run.WaitAsync(Left(start, deadline), rt.TimeProvider, cancellationToken).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    announced.MarkPassed();
                    throw new OperationCanceledException();
                }
                finally
                {
                    // On a timeout or a caller cancellation alike: cancels the token, releases it only once the abandoned call ended, and observes the
                    // call's fault, even one that landed just now.
                    d.ReleaseAfter(run);
                }

                _storedEntryId = result.Entry?.Id;
                _admissionCode = result.Reason;
                _admission = result.Status switch
                {
                    StoreStatus.Stored => ChatAdmissionResult.Stored,
                    StoreStatus.Replaced => ChatAdmissionResult.Replaced,
                    StoreStatus.RejectedTooLarge => ChatAdmissionResult.RejectedTooLarge,
                    StoreStatus.RejectedStaleScope => ChatAdmissionResult.RejectedStaleScope,
                    StoreStatus.RejectedByPolicy => ChatAdmissionResult.RejectedByPolicy,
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
            _admissionFallback = ChatConstants.Reasons.Timeout;
            rt.RecordFallback(prepared, ChatConstants.Stages.Admission, ChatConstants.Reasons.Timeout, ex, deadline);
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _admission = ChatAdmissionResult.Failed;
            _admissionFallback = ChatConstants.Reasons.Error;
            rt.RecordFallback(prepared, ChatConstants.Stages.Admission, ChatConstants.Reasons.Error, ex, deadline);
            return;
        }

        TimeSpan elapsed = rt.TimeProvider.GetElapsedTime(start);
        if (elapsed > deadline)
        {
            _admission = ChatAdmissionResult.TimedOut;
            _admissionFallback = ChatConstants.Reasons.Timeout;
            rt.RecordFallback(prepared, ChatConstants.Stages.Admission, ChatConstants.Reasons.Timeout, null, deadline, elapsed);
        }
    }

    // What is left of a deadline counted from start, so a wait that begins late still ends on time.
    private TimeSpan Left(long start, TimeSpan deadline)
    {
        TimeSpan left = deadline - rt.TimeProvider.GetElapsedTime(start);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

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
                stage = ChatConstants.Stages.Probe;
                reason = ChatConstants.Reasons.Abandoned;
            }
        }
        else
        {
            kind = ChatOutcomeKind.CacheUnavailable;
            stage = ChatConstants.Stages.Probe;
            reason = _probeTimedOut ? ChatConstants.Reasons.Timeout : ChatConstants.Reasons.Abandoned;
        }

        if (_rejectionCode is not null)
        {
            kind = ChatOutcomeKind.HitRejected;
            if (_rejectionFallback is not null && stage is null)
            {
                stage = _rejectionStage ?? ChatConstants.Stages.Verifier;
                reason = _rejectionFallback;
            }
        }
        else if (_served)
        {
            kind = kind == ChatOutcomeKind.WouldHitExact ? ChatOutcomeKind.ServedExact : ChatOutcomeKind.ServedSemantic;
        }

        if (_admissionFallback is not null && stage is null)
        {
            stage = ChatConstants.Stages.Admission;
            reason = _admissionFallback;
        }

        TimeSpan total = rt.TimeProvider.GetElapsedTime(_start);
        TimeSpan overhead = total > _providerDuration ? total - _providerDuration : TimeSpan.Zero;
        bool matched = kind is ChatOutcomeKind.WouldHitExact or ChatOutcomeKind.WouldHitSemantic
            or ChatOutcomeKind.ServedExact or ChatOutcomeKind.ServedSemantic or ChatOutcomeKind.HitRejected;
        CacheLookupResult nearMiss = kind == ChatOutcomeKind.WouldMiss && _probe is { } missed ? missed.NearMiss : CacheLookupResult.Miss;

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
            MatchedEntry = HandleOf(entryId),
            StoredEntry = HandleOf(_storedEntryId),
            Admission = _admission,
            AdmissionCode = _admissionCode,
            RejectionCode = _rejectionCode,
            ProviderResult = ProviderResult,
            FallbackStage = stage,
            FallbackReason = reason,
            ModelId = ResponseModelId ?? prepared.View.ModelId,
            InputTokens = InputTokens,
            OutputTokens = OutputTokens,
            OverheadDuration = overhead,
            ProbeDuration = probeDuration,
            ProviderDuration = _providerDuration,
            Question = Captured(prepared.View.Question, options),
            MatchedUsage = matched ? _probe?.Entry?.Response.Usage : null,
            MatchedEntryAge = matched ? _probe?.EntryAge : null,
            MatchedQuestion = matched ? Captured(_probe?.Entry?.Question, options) : null,
            NearMissSimilarity = nearMiss.IsHit ? nearMiss.Similarity : null,
            NearMissQuestion = Captured(nearMiss.Entry?.Question, options),
            Review = _reviewAnswer is { } fresh && _probe?.Entry is { } cached
                ? new ChatReviewSample(Cut(prepared.Question, options), Cut(cached.Question, options), Cut(fresh, options), Cut(cached.Response.Text, options), similarity ?? 0f)
                : null,
        };
    }

    // The handle keeps the scope inside its delegate: the outcome never carries it.
    private ChatEntryHandle? HandleOf(Guid? id)
    {
        if (id is not { } entryId)
        {
            return null;
        }

        if (_probe?.Scoped is { } scoped)
        {
            return new ChatEntryHandle(entryId, token => scoped.RemoveAsync(entryId, token));
        }

        return _probe?.CacheScope is { } scope && rt.Engine?.Store is { } store
            ? new ChatEntryHandle(entryId, token => store.RemoveAsync(scope, entryId, token))
            : null;
    }

    // Outside a review sample, question text leaves the middleware only with CaptureText.
    private static string? Captured(string? text, SemdisChatOptions options) => options.CaptureText && text is not null ? Cut(text, options) : null;

    private static string Cut(string text, SemdisChatOptions options) => text.Length > options.MaxCapturedChars ? text[..options.MaxCapturedChars] : text;
}
