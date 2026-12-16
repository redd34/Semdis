using System.Diagnostics;

namespace Semdis;

/// <summary>Runs the probe: resolve scope, exact lookup, embed after an exact miss, semantic lookup. Never throws: every fault becomes a field of the returned <see cref="ChatProbe"/>.</summary>
internal static class ChatProbeRunner
{
    private enum StageStatus
    {
        Ok,
        Timeout,
        Error,
        Abandoned,
        CallerCanceled,
    }

    public static async Task<ChatProbe> RunAsync(ChatRuntime rt, PreparedChatRequest p, CancellationToken probeToken, CancellationToken callerToken, bool yieldFirst = false)
    {
        var probe = new ChatProbe();
        if (yieldFirst)
        {
            // Concurrent mode: hand the thread back to the caller at once so the provider call starts before any synchronous resolver, store or embedder work.
            await Task.Yield();
        }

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
            Fail(rt, p, probe, "probe", "error", ex, TimeSpan.Zero);
        }

        probe.Duration = rt.TimeProvider.GetElapsedTime(start);
        return probe;
    }

    private static async Task CoreAsync(ChatRuntime rt, PreparedChatRequest p, ChatProbe probe, CancellationToken probeToken, CancellationToken callerToken)
    {
        SemdisChatOptions options = p.Settings.Options;
        SemdisChatTimeouts timeouts = options.Timeouts;

        // P1: the scope is resolved per request and never captured at registration.
        (StageStatus status, ChatScopeResolution resolution, Exception? error) = await StageAsync(
            rt, p, "scope", timeouts.ScopeResolution, "semdis.scope.resolve",
            ct => rt.Dependencies.ScopeResolver.ResolveAsync(p.ResolverView ?? p.View, ct), probeToken, callerToken).ConfigureAwait(false);
        if (status != StageStatus.Ok)
        {
            ScopeFailure(rt, p, probe, status, error, timeouts.ScopeResolution);
            return;
        }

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
            probe.Version = store.GetScopeVersion(cacheScope); // before any await: a later invalidation must reject admission
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            probe.Kind = ChatOutcomeKind.Bypassed;
            probe.Bypass = BypassReason.ScopeError;
            Fail(rt, p, probe, "scope", "error", ex, TimeSpan.Zero, keepKind: true);
            return;
        }

        string question = p.Question;

        // P3: exact lookup. A hit means no embedding at all.
        (StageStatus exactStatus, CacheLookupResult exact, Exception? exactError) = Sync(rt, p, "exact", timeouts.ExactLookup, () => store.FindExact(cacheScope, question));
        if (exactStatus != StageStatus.Ok)
        {
            Fail(rt, p, probe, "exact", exactStatus == StageStatus.Timeout ? "timeout" : "error", exactError, timeouts.ExactLookup, reported: true);
            return;
        }

        if (exact.IsHit)
        {
            SetHit(probe, ChatOutcomeKind.WouldHitExact, exact);
            return;
        }

        // P4: embed only after an exact miss.
        IEmbedder embedder = rt.Engine.Embedder;
        (StageStatus embedStatus, ReadOnlyMemory<float> vector, Exception? embedError) = await StageAsync(
            rt, p, "embedding", timeouts.Embedding, "semdis.embed",
            async ct => await embedder.EmbedAsync(question, ct).ConfigureAwait(false), probeToken, callerToken).ConfigureAwait(false);
        if (embedStatus == StageStatus.Ok && vector.Length != embedder.Identity.Dimensions)
        {
            embedStatus = StageStatus.Error;
            embedError = new InvalidOperationException("The embedder returned a vector of the wrong dimension.");
        }

        if (embedStatus != StageStatus.Ok)
        {
            StageFailure(rt, p, probe, "embedding", embedStatus, embedError, timeouts.Embedding);
            return;
        }

        // P5: semantic lookup.
        (StageStatus similarStatus, CacheLookupResult similar, Exception? similarError) = Sync(rt, p, "semantic", timeouts.SemanticLookup, () => store.FindSimilar(cacheScope, vector.Span));
        if (similarStatus != StageStatus.Ok)
        {
            Fail(rt, p, probe, "semantic", similarStatus == StageStatus.Timeout ? "timeout" : "error", similarError, timeouts.SemanticLookup, reported: true);
            return;
        }

        if (similar.IsHit)
        {
            SetHit(probe, ChatOutcomeKind.WouldHitSemantic, similar);
            return;
        }

        probe.Kind = ChatOutcomeKind.WouldMiss;
        probe.Vector = vector;
        probe.HasVector = true;
    }

    // The degraded path for caches that do not expose their stages: one combined deadline, and admission embeds again.
    private static async Task DegradedAsync(ChatRuntime rt, PreparedChatRequest p, ChatProbe probe, SemdisScope scope, CancellationToken probeToken, CancellationToken callerToken)
    {
        SemdisChatTimeouts timeouts = p.Settings.Options.Timeouts;
        TimeSpan combined = timeouts.ExactLookup + timeouts.Embedding + timeouts.SemanticLookup;
        ISemdisScopedCache scoped;
        try
        {
            scoped = rt.Cache.ForScope(scope);
            probe.Version = scoped.ScopeVersion;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            probe.Kind = ChatOutcomeKind.Bypassed;
            probe.Bypass = BypassReason.ScopeError;
            Fail(rt, p, probe, "scope", "error", ex, TimeSpan.Zero, keepKind: true);
            return;
        }

        probe.Scoped = scoped;
        string question = p.Question;
        (StageStatus status, CacheLookupResult result, Exception? error) = await StageAsync(
            rt, p, "exact", combined, "semdis.cache.lookup",
            ct => scoped.GetAsync(question, ct), probeToken, callerToken).ConfigureAwait(false);
        if (status != StageStatus.Ok)
        {
            StageFailure(rt, p, probe, "exact", status, error, combined);
            return;
        }

        if (result.IsHit)
        {
            SetHit(probe, result.MatchKind == CacheMatchKind.Exact ? ChatOutcomeKind.WouldHitExact : ChatOutcomeKind.WouldHitSemantic, result);
            return;
        }

        probe.Kind = ChatOutcomeKind.WouldMiss;
    }

    private static void SetHit(ChatProbe probe, ChatOutcomeKind kind, CacheLookupResult result)
    {
        probe.Kind = kind;
        probe.MatchKind = result.MatchKind;
        probe.Similarity = result.Similarity;
        probe.EntryId = result.Entry?.Id;
    }

    private static async ValueTask<(StageStatus Status, T Value, Exception? Error)> StageAsync<T>(
        ChatRuntime rt,
        PreparedChatRequest p,
        string stage,
        TimeSpan timeout,
        string activityName,
        Func<CancellationToken, ValueTask<T>> work,
        CancellationToken probeToken,
        CancellationToken callerToken)
    {
        using Activity? activity = ChatRuntime.StartChild(p, activityName);
        using Deadline deadline = Deadline.Start(rt.TimeProvider, timeout, probeToken);
        long start = rt.TimeProvider.GetTimestamp();
        StageStatus status = StageStatus.Ok;
        T value = default!;
        Exception? error = null;
        try
        {
            value = await work(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            error = ex;
            status = callerToken.IsCancellationRequested ? StageStatus.CallerCanceled
                : probeToken.IsCancellationRequested ? StageStatus.Abandoned
                : deadline.Expired ? StageStatus.Timeout
                : StageStatus.Error;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex;
            status = StageStatus.Error;
        }

        Record(rt, stage, status, rt.TimeProvider.GetElapsedTime(start));
        return (status, value, error);
    }

    private static (StageStatus Status, T Value, Exception? Error) Sync<T>(ChatRuntime rt, PreparedChatRequest p, string stage, TimeSpan timeout, Func<T> work)
    {
        using Activity? activity = ChatRuntime.StartChild(p, "semdis.cache.lookup");
        long start = rt.TimeProvider.GetTimestamp();
        T value = default!;
        StageStatus status = StageStatus.Ok;
        Exception? error = null;
        try
        {
            value = work();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex;
            status = StageStatus.Error;
        }

        TimeSpan elapsed = rt.TimeProvider.GetElapsedTime(start);
        if (status == StageStatus.Ok && elapsed > timeout)
        {
            // Detective deadline: the call cannot be pre-empted, so the late result is discarded.
            status = StageStatus.Timeout;
            rt.RecordFallback(p, stage, "timeout", null, timeout, elapsed);
            Record(rt, stage, status, elapsed);
            return (status, default!, null);
        }

        Record(rt, stage, status, elapsed);
        return (status, value, error);
    }

    private static void Record(ChatRuntime rt, string stage, StageStatus status, TimeSpan elapsed)
    {
        if (status is StageStatus.Abandoned or StageStatus.CallerCanceled)
        {
            return;
        }

        string label = status switch
        {
            StageStatus.Ok => "ok",
            StageStatus.Timeout => "timeout",
            _ => "error",
        };

        if (string.Equals(stage, "embedding", StringComparison.Ordinal))
        {
            SemdisChatTelemetry.EmbeddingDuration.Record(elapsed.TotalSeconds, rt.CacheTag, new KeyValuePair<string, object?>(ChatTags.Status, label));
        }
        else if (string.Equals(stage, "exact", StringComparison.Ordinal) || string.Equals(stage, "semantic", StringComparison.Ordinal))
        {
            SemdisChatTelemetry.LookupDuration.Record(elapsed.TotalSeconds, rt.CacheTag, new KeyValuePair<string, object?>(ChatTags.Stage, stage), new KeyValuePair<string, object?>(ChatTags.Status, label));
        }
    }

    private static void ScopeFailure(ChatRuntime rt, PreparedChatRequest p, ChatProbe probe, StageStatus status, Exception? error, TimeSpan timeout)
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
                Fail(rt, p, probe, "scope", timedOut ? "timeout" : "error", error, timeout, keepKind: true);
                break;
        }
    }

    private static void StageFailure(ChatRuntime rt, PreparedChatRequest p, ChatProbe probe, string stage, StageStatus status, Exception? error, TimeSpan timeout)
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
                Fail(rt, p, probe, stage, status == StageStatus.Timeout ? "timeout" : "error", error, timeout);
                break;
        }
    }

    private static void Abandon(ChatProbe probe)
    {
        probe.Kind = ChatOutcomeKind.CacheUnavailable;
        probe.FallbackStage = "probe";
        probe.FallbackReason = "abandoned";
    }

    private static void Fail(ChatRuntime rt, PreparedChatRequest p, ChatProbe probe, string stage, string reason, Exception? error, TimeSpan timeout, bool keepKind = false, bool reported = false)
    {
        if (!keepKind)
        {
            probe.Kind = ChatOutcomeKind.CacheUnavailable;
        }

        probe.FallbackStage = stage;
        probe.FallbackReason = reason;
        if (!(reported && string.Equals(reason, "timeout", StringComparison.Ordinal)))
        {
            rt.RecordFallback(p, stage, reason, error, timeout);
        }
    }
}
