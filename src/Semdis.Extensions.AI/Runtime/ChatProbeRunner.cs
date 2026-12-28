using System.Diagnostics;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Observation;
using Semdis.Extensions.AI.Options;
using Semdis.Extensions.AI.Scoping;
using Semdis.Extensions.AI.Telemetry;
using Semdis.Resilience;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>Runs the probe: resolve scope, exact lookup, embed after an exact miss, semantic lookup. Never throws: every fault becomes a field of the returned <see cref="ChatProbe"/>.</summary>
public class ChatProbeRunner : IChatProbeRunner
{
    private enum StageStatus
    {
        Ok,
        Timeout,
        Error,
        Abandoned,
        CallerCanceled,
    }

    /// <summary>Gets the shared instance.</summary>
    public static ChatProbeRunner Default { get; } = new();

    /// <inheritdoc/>
    public virtual async Task<ChatProbe> RunAsync(IChatRuntime rt, PreparedChatRequest p, CancellationToken probeToken, CancellationToken callerToken)
    {
        var probe = new ChatProbe();
        long start = rt.TimeProvider.GetTimestamp();
        try
        {
            await CoreAsync(rt, p, probe, probeToken, callerToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            probe.CallerCanceled = true;
        }
        catch (OperationCanceledException) when (probeToken.IsCancellationRequested)
        {
            Abandon(probe);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Fail(rt, p, probe, ChatConstants.Stages.Probe, ChatConstants.Reasons.Error, ex, TimeSpan.Zero);
        }

        probe.Duration = rt.TimeProvider.GetElapsedTime(start);
        return probe;
    }

    private static async Task CoreAsync(IChatRuntime rt, PreparedChatRequest p, ChatProbe probe, CancellationToken probeToken, CancellationToken callerToken)
    {
        SemdisChatOptions options = p.Settings.Options;
        SemdisChatTimeouts timeouts = options.Timeouts;

        // An abandoned or cancelled probe stops before every stage: the throw becomes the abandoned or cancelled result in RunAsync.
        probeToken.ThrowIfCancellationRequested();

        // P1: the scope is resolved per request and never captured at registration.
        (StageStatus status, ChatScopeResolution resolution, Exception? error) = await StageAsync(
            rt, p, ChatConstants.Stages.Scope, timeouts.ScopeResolution, ChatConstants.Telemetry.Activities.ScopeResolve,
            ct => rt.Dependencies.ScopeResolver.ResolveAsync(p.ResolverView ?? p.View, ct), probeToken, callerToken).ConfigureAwait(false);
        if (status != StageStatus.Ok)
        {
            ScopeFailure(rt, p, probe, status, error, timeouts.ScopeResolution);
            return;
        }

        probeToken.ThrowIfCancellationRequested();

        if (!resolution.IsResolved
            || string.IsNullOrWhiteSpace(resolution.TenantId)
            || string.IsNullOrWhiteSpace(resolution.AuthorizationScope)
            || string.IsNullOrWhiteSpace(resolution.KnowledgeRevision))
        {
            probe.Kind = ChatOutcomeKind.Bypassed;
            probe.Bypass = BypassReason.ScopeUnresolved;
            return;
        }

        var scope = new SemdisScope
        {
            TenantId = resolution.TenantId,
            AuthorizationScope = resolution.AuthorizationScope,
            KnowledgeRevision = resolution.KnowledgeRevision,
            RequestContext = p.Fingerprint.Value,
        };

        if (rt.Engine is null)
        {
            await DegradedAsync(rt, p, probe, scope, probeToken, callerToken).ConfigureAwait(false);
            return;
        }

        CacheScope cacheScope;
        ISemdisStore store = rt.Engine.Store;
        try
        {
            cacheScope = scope.Bind(rt.Engine.Embedder.Identity);
            probe.CacheScope = cacheScope;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            probe.Kind = ChatOutcomeKind.Bypassed;
            probe.Bypass = BypassReason.ScopeError;
            Fail(rt, p, probe, ChatConstants.Stages.Scope, ChatConstants.Reasons.Error, ex, TimeSpan.Zero, keepKind: true);
            return;
        }

        string question = p.Question;
        probeToken.ThrowIfCancellationRequested();

        // P3: the scope version, then the exact lookup, as one store stage under the exact-lookup deadline. The version is read before any lookup, so an
        // invalidation after it rejects the admission. A hit means no embedding at all.
        (StageStatus exactStatus, (long Version, CacheLookupResult Result) exact, Exception? exactError) = await LookupAsync(
            rt, p, ChatConstants.Stages.Exact, timeouts.ExactLookup,
            async ct => (await store.GetScopeVersionAsync(cacheScope, ct).ConfigureAwait(false), await store.FindExactAsync(cacheScope, question, ct).ConfigureAwait(false)),
            probeToken, callerToken).ConfigureAwait(false);
        if (exactStatus != StageStatus.Ok)
        {
            StageFailure(rt, p, probe, ChatConstants.Stages.Exact, exactStatus, exactError, timeouts.ExactLookup, reported: true);
            return;
        }

        probe.Version = exact.Version;
        bool mustReplace = false;
        if (exact.Result.IsHit)
        {
            SetHit(rt, probe, ChatOutcomeKind.WouldHitExact, exact.Result);

            // An answer that lost its sources or is too old is not served. The question is embedded all the same, so that the provider's answer can take its place.
            mustReplace = p.Settings.Mode == SemdisChatMode.Serve && (ChatProbe.LostSources(exact.Result.Entry) || !options.ServesAge(probe.EntryAge));
            if (!mustReplace)
            {
                return;
            }
        }

        // P4: embed only after an exact miss.
        IEmbedder embedder = rt.Engine.Embedder;
        (StageStatus embedStatus, ReadOnlyMemory<float> vector, Exception? embedError) = await StageAsync(
            rt, p, ChatConstants.Stages.Embedding, options.EmbeddingLimit, ChatConstants.Telemetry.Activities.Embed,
            async ct => await embedder.EmbedAsync(question, ct).ConfigureAwait(false), probeToken, callerToken).ConfigureAwait(false);
        if (embedStatus == StageStatus.Ok && vector.Length != embedder.Identity.Dimensions)
        {
            embedStatus = StageStatus.Error;
            embedError = new InvalidOperationException(ChatConstants.Messages.EmbedderWrongDimension);
        }

        if (embedStatus != StageStatus.Ok)
        {
            if (!mustReplace)
            {
                StageFailure(rt, p, probe, ChatConstants.Stages.Embedding, embedStatus, embedError, options.EmbeddingLimit);
            }

            return;
        }

        // Kept for a semantic hit too: the fresh answer is stored when the hit turns out to be too distant to serve.
        probe.Vector = vector;
        probe.HasVector = true;
        if (mustReplace)
        {
            return;
        }

        if (question.Length > options.MaxSemanticQuestionChars)
        {
            probe.Kind = ChatOutcomeKind.WouldMiss;
            return;
        }

        // P5: semantic lookup.
        probeToken.ThrowIfCancellationRequested();
        int count = p.Settings.Mode == SemdisChatMode.Serve ? options.MaxCandidates : 1; // only Serve can refuse a match and take the next
        float? nearMissFloor = options.NearMissFloor is { } value && value < store.SimilarityThreshold ? value : null;
        (StageStatus similarStatus, IReadOnlyList<CacheLookupResult> similar, Exception? similarError) = await LookupAsync(
            rt, p, ChatConstants.Stages.Semantic, timeouts.SemanticLookup, ct => FindSimilarAsync(store, cacheScope, vector, count, nearMissFloor, ct), probeToken, callerToken).ConfigureAwait(false);
        if (similarStatus != StageStatus.Ok)
        {
            StageFailure(rt, p, probe, ChatConstants.Stages.Semantic, similarStatus, similarError, timeouts.SemanticLookup, reported: true);
            return;
        }

        CacheLookupResult[] found = [.. similar.Where(match => match.IsHit && !TooLongForSemantic(options, question, match))];
        CacheLookupResult[] matches = nearMissFloor is null ? found : [.. found.Where(match => match.Similarity >= store.SimilarityThreshold)];
        if (matches.Length > 0)
        {
            SetHit(rt, probe, ChatOutcomeKind.WouldHitSemantic, matches[0]);
            probe.RunnersUp = matches[1..];
            return;
        }

        // What is left is below the threshold: it is reported and never served. Without a floor the comparison is always false.
        probe.NearMiss = found.FirstOrDefault(match => match.Similarity >= nearMissFloor);
        probe.Kind = ChatOutcomeKind.WouldMiss;
    }

    // One match above the threshold is the plain lookup, which every store has and which costs the least.
    private static async ValueTask<IReadOnlyList<CacheLookupResult>> FindSimilarAsync(
        ISemdisStore store, CacheScope scope, ReadOnlyMemory<float> vector, int count, float? nearMissFloor, CancellationToken cancellationToken) =>
        count == 1 && nearMissFloor is null
            ? [await store.FindSimilarAsync(scope, vector, cancellationToken: cancellationToken).ConfigureAwait(false)]
            : await store.FindCandidatesAsync(scope, vector, count, nearMissFloor, cancellationToken).ConfigureAwait(false);

    // The degraded path for caches that do not expose their stages: one combined deadline, and admission embeds again.
    private static async Task DegradedAsync(IChatRuntime rt, PreparedChatRequest p, ChatProbe probe, SemdisScope scope, CancellationToken probeToken, CancellationToken callerToken)
    {
        SemdisChatTimeouts timeouts = p.Settings.Options.Timeouts;
        TimeSpan combined = timeouts.ExactLookup + timeouts.Embedding + timeouts.SemanticLookup;
        ISemdisScopedCache scoped;
        try
        {
            scoped = rt.Cache.ForScope(scope);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            probe.Kind = ChatOutcomeKind.Bypassed;
            probe.Bypass = BypassReason.ScopeError;
            Fail(rt, p, probe, ChatConstants.Stages.Scope, ChatConstants.Reasons.Error, ex, TimeSpan.Zero, keepKind: true);
            return;
        }

        string question = p.Question;
        probeToken.ThrowIfCancellationRequested();

        // The scope version is read first, under the same deadline as the lookup, so a slow or failing read is a cache failure like the lookup's own.
        // The call is raced against the deadline, so a cache that ignores its token still ends the stage, and with it the probe, on time.
        (StageStatus status, (long Version, CacheLookupResult Result) read, Exception? error) = await StageAsync(
            rt, p, ChatConstants.Stages.Exact, combined, ChatConstants.Telemetry.Activities.CacheLookup,
            async ct => (await scoped.GetScopeVersionAsync(ct).ConfigureAwait(false), await scoped.GetAsync(question, ct).ConfigureAwait(false)),
            probeToken, callerToken, raced: true).ConfigureAwait(false);
        if (status != StageStatus.Ok)
        {
            StageFailure(rt, p, probe, ChatConstants.Stages.Exact, status, error, combined);
            return;
        }

        probe.Version = read.Version;
        probe.Scoped = scoped;
        CacheLookupResult result = read.Result;
        if (result.IsHit && !TooLongForSemantic(p.Settings.Options, question, result))
        {
            SetHit(rt, probe, result.MatchKind == CacheMatchKind.Exact ? ChatOutcomeKind.WouldHitExact : ChatOutcomeKind.WouldHitSemantic, result);
            return;
        }

        probe.Kind = ChatOutcomeKind.WouldMiss;
    }

    // Shared text dominates the vector of a long prompt, on either side of the comparison, so such a match says little about the question itself.
    private static bool TooLongForSemantic(SemdisChatOptions options, string question, CacheLookupResult result) =>
        result.MatchKind != CacheMatchKind.Exact && Math.Max(question.Length, result.Entry?.Question.Length ?? 0) > options.MaxSemanticQuestionChars;

    private static void SetHit(IChatRuntime rt, ChatProbe probe, ChatOutcomeKind kind, CacheLookupResult result)
    {
        probe.Kind = kind;
        probe.UseMatch(result, rt.TimeProvider.GetUtcNow()); // the age is read once, so that the probe and the handler cannot disagree
    }

    // A stage under a deadline token. Raced, a call that goes asynchronous is also abandoned when the token is cancelled: the token is released only once
    // the call ends, with its fault observed, so a call that ignores the token or never returns cannot hold the probe past the deadline.
    private static async ValueTask<(StageStatus Status, T Value, Exception? Error)> StageAsync<T>(
        IChatRuntime rt,
        PreparedChatRequest p,
        string stage,
        TimeSpan timeout,
        string activityName,
        Func<CancellationToken, ValueTask<T>> work,
        CancellationToken probeToken,
        CancellationToken callerToken,
        bool raced = false)
    {
        using Activity? activity = rt.StartChild(p, activityName);
        Deadline deadline = Deadline.Start(rt.TimeProvider, timeout, probeToken);
        _ = deadline.Announce(rt.TimeProvider, timeout);
        long start = rt.TimeProvider.GetTimestamp();
        Task<T>? pending = null;
        StageStatus status = StageStatus.Ok;
        T value = default!;
        Exception? error = null;
        try
        {
            ValueTask<T> call = work(deadline.Token);
            if (raced && !call.IsCompleted)
            {
                pending = call.AsTask();
                value = await pending.WaitAsync(deadline.Token).ConfigureAwait(false);
            }
            else
            {
                value = await call.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException ex)
        {
            error = ex;
            if (callerToken.IsCancellationRequested)
            {
                status = StageStatus.CallerCanceled;
            }
            else if (probeToken.IsCancellationRequested)
            {
                status = StageStatus.Abandoned;
            }
            else
            {
                status = deadline.Expired ? StageStatus.Timeout : StageStatus.Error;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex;
            status = StageStatus.Error;
        }
        finally
        {
            if (pending is null)
            {
                deadline.Dispose();
            }
            else
            {
                deadline.ReleaseAfter(pending);
            }
        }

        Record(rt, stage, status, rt.TimeProvider.GetElapsedTime(start));
        return (status, value, error);
    }

    // A store stage. The store gets a token that the stage deadline, the probe and the caller all cancel.
    // A call that completes synchronously (the in-memory store) costs one linked token source: no timer, no task, no thread hop. It cannot be pre-empted,
    // so an overrun is caught afterwards and its late result discarded (a detective deadline).
    // A call that goes asynchronous (a database) is raced against what is left of the deadline. When the deadline wins, the call's token is cancelled, and
    // released only once the call ends, with its fault observed: a store that ignores the token, or never returns, cannot hold the probe past the deadline.
    // Every timeout is recorded here.
    private static async ValueTask<(StageStatus Status, T Value, Exception? Error)> LookupAsync<T>(
        IChatRuntime rt,
        PreparedChatRequest p,
        string stage,
        TimeSpan timeout,
        Func<CancellationToken, ValueTask<T>> work,
        CancellationToken probeToken,
        CancellationToken callerToken)
    {
        using Activity? activity = rt.StartChild(p, ChatConstants.Telemetry.Activities.CacheLookup);
        long start = rt.TimeProvider.GetTimestamp();
        Deadline deadline = Deadline.Linked(probeToken);
        CallDeadline announced = deadline.Announce(rt.TimeProvider, timeout);
        Task<T>? pending = null;
        T value = default!;
        StageStatus status = StageStatus.Ok;
        Exception? error = null;
        try
        {
            ValueTask<T> call = work(deadline.Token);
            if (call.IsCompleted)
            {
                value = await call.ConfigureAwait(false);
            }
            else
            {
                pending = call.AsTask();
                TimeSpan left = timeout - rt.TimeProvider.GetElapsedTime(start);
                value = await pending.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, rt.TimeProvider, probeToken).ConfigureAwait(false);
            }
        }
        catch (TimeoutException ex) when (pending is not null && !ReferenceEquals(ex, pending.Exception?.InnerException))
        {
            status = StageStatus.Timeout; // the deadline won the race; a TimeoutException of the store's own is a store error
            announced.MarkPassed();
        }
        catch (OperationCanceledException ex)
        {
            // Our deadline never cancels the token before the race is lost, so a cancellation here is the caller's, the probe's or the store's own.
            error = ex;
            status = (callerToken.IsCancellationRequested, probeToken.IsCancellationRequested) switch
            {
                (true, _) => StageStatus.CallerCanceled,
                (_, true) => StageStatus.Abandoned,
                _ => StageStatus.Error,
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex;
            status = StageStatus.Error;
        }
        finally
        {
            if (pending is null)
            {
                deadline.Dispose();
            }
            else
            {
                deadline.ReleaseAfter(pending);
            }
        }

        TimeSpan elapsed = rt.TimeProvider.GetElapsedTime(start);
        if (status == StageStatus.Ok && elapsed > timeout)
        {
            status = StageStatus.Timeout;
            value = default!;
            rt.RecordFallback(p, stage, ChatConstants.Reasons.Timeout, null, timeout, elapsed);
        }
        else if (status == StageStatus.Timeout)
        {
            rt.RecordFallback(p, stage, ChatConstants.Reasons.Timeout, null, timeout);
        }

        Record(rt, stage, status, elapsed);
        return (status, value, error);
    }

    private static void Record(IChatRuntime rt, string stage, StageStatus status, TimeSpan elapsed)
    {
        if (status is StageStatus.Abandoned or StageStatus.CallerCanceled)
        {
            return;
        }

        string label = status switch
        {
            StageStatus.Ok => ChatConstants.Telemetry.Values.StatusOk,
            StageStatus.Timeout => ChatConstants.Telemetry.Values.StatusTimeout,
            _ => ChatConstants.Telemetry.Values.StatusError,
        };

        if (string.Equals(stage, ChatConstants.Stages.Embedding, StringComparison.Ordinal))
        {
            SemdisChatTelemetry.EmbeddingDuration.Record(elapsed.TotalSeconds, rt.CacheTag, new KeyValuePair<string, object?>(ChatTags.Status, label));
        }
        else if (string.Equals(stage, ChatConstants.Stages.Exact, StringComparison.Ordinal) || string.Equals(stage, ChatConstants.Stages.Semantic, StringComparison.Ordinal))
        {
            SemdisChatTelemetry.LookupDuration.Record(elapsed.TotalSeconds, rt.CacheTag, new KeyValuePair<string, object?>(ChatTags.Stage, stage), new KeyValuePair<string, object?>(ChatTags.Status, label));
        }
    }

    private static void ScopeFailure(IChatRuntime rt, PreparedChatRequest p, ChatProbe probe, StageStatus status, Exception? error, TimeSpan timeout)
    {
        switch (status)
        {
            case StageStatus.CallerCanceled:
                probe.CallerCanceled = true;
                break;
            case StageStatus.Abandoned:
                Abandon(probe);
                break;
            default:
                bool timedOut = status == StageStatus.Timeout;
                probe.Kind = ChatOutcomeKind.Bypassed;
                probe.Bypass = timedOut ? BypassReason.ScopeTimeout : BypassReason.ScopeError;
                Fail(rt, p, probe, ChatConstants.Stages.Scope, timedOut ? ChatConstants.Reasons.Timeout : ChatConstants.Reasons.Error, error, timeout, keepKind: true);
                break;
        }
    }

    private static void StageFailure(IChatRuntime rt, PreparedChatRequest p, ChatProbe probe, string stage, StageStatus status, Exception? error, TimeSpan timeout, bool reported = false)
    {
        switch (status)
        {
            case StageStatus.CallerCanceled:
                probe.CallerCanceled = true;
                break;
            case StageStatus.Abandoned:
                Abandon(probe);
                break;
            default:
                Fail(rt, p, probe, stage, status == StageStatus.Timeout ? ChatConstants.Reasons.Timeout : ChatConstants.Reasons.Error, error, timeout, reported: reported);
                break;
        }
    }

    private static void Abandon(ChatProbe probe)
    {
        probe.Kind = ChatOutcomeKind.CacheUnavailable;
        probe.FallbackStage = ChatConstants.Stages.Probe;
        probe.FallbackReason = ChatConstants.Reasons.Abandoned;
    }

    private static void Fail(IChatRuntime rt, PreparedChatRequest p, ChatProbe probe, string stage, string reason, Exception? error, TimeSpan timeout, bool keepKind = false, bool reported = false)
    {
        if (!keepKind)
        {
            probe.Kind = ChatOutcomeKind.CacheUnavailable;
        }

        probe.FallbackStage = stage;
        probe.FallbackReason = reason;
        if (!(reported && string.Equals(reason, ChatConstants.Reasons.Timeout, StringComparison.Ordinal)))
        {
            rt.RecordFallback(p, stage, reason, error, timeout);
        }
    }
}
