using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Runtime;
using Semdis.Extensions.AI.Verification;

namespace Semdis.Extensions.AI.Tests;

public sealed class ServeVerifierTests
{
    private const string Q = "how do i return an item";

    [Fact]
    public async Task Accepting_verifier_lets_the_hit_be_served_and_sees_the_cached_answer()
    {
        ScriptedVerifier verifier = ScriptedVerifier.Accepting();
        using var rig = Rig.Serve(deps: d => d.Verifier = verifier);
        await rig.SendAsync(Q);
        Assert.Equal(0, verifier.Calls); // a miss is never verified

        ChatResponse served = await rig.SendAsync(Q);

        Assert.Equal(1, verifier.Calls);
        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal("answer 1", served.Text);
        ChatHitCandidate seen = verifier.Last!.Value;
        Assert.Equal(Q, seen.CachedQuestion);
        Assert.Equal("answer 1", seen.CachedAnswer);
        Assert.Equal(CacheMatchKind.Exact, seen.MatchKind);
        Assert.Equal(Q, seen.Request.Question);
        Assert.Equal(ChatOutcomeKind.ServedExact, rig.Observer.Outcomes[1].Kind);
    }

    [Fact]
    public async Task Rejecting_verifier_turns_the_hit_into_a_miss_that_calls_the_provider()
    {
        ScriptedVerifier verifier = ScriptedVerifier.Rejecting("stale_policy");
        using var rig = Rig.Serve(deps: d => d.Verifier = verifier);
        await rig.SendAsync(Q);

        ChatResponse response = await rig.SendAsync(Q);

        Assert.Equal(2, rig.Inner.Calls);
        Assert.Equal("answer 2", response.Text);
        ChatCacheOutcome outcome = rig.Observer.Outcomes[1];
        Assert.Equal(ChatOutcomeKind.HitRejected, outcome.Kind);
        Assert.Equal("stale_policy", outcome.RejectionCode);
        Assert.Equal(CacheMatchKind.Exact, outcome.MatchKind);
        Assert.Equal(ChatProviderResult.Succeeded, outcome.ProviderResult);
        Assert.Equal(ChatAdmissionResult.SkippedWouldHit, outcome.Admission);
        Assert.Null(outcome.FallbackStage); // a plain rejection is a decision, not a failure
        Assert.Equal(1, rig.Store.StoreCalls);
    }

    [Fact]
    public async Task Rejection_without_a_code_gets_the_default_code_and_long_codes_are_cut()
    {
        ScriptedVerifier verifier = ScriptedVerifier.Rejecting();
        using var rig = Rig.Serve(deps: d => d.Verifier = verifier);
        await rig.SendAsync(Q);
        await rig.SendAsync(Q);
        verifier.Script = (_, _) => new ValueTask<ChatHitVerdict>(ChatHitVerdict.Reject(new string('c', 200)));

        await rig.SendAsync(Q);

        Assert.Equal("verifier_rejected", rig.Observer.Outcomes[1].RejectionCode);
        Assert.Equal(64, rig.Observer.Outcomes[2].RejectionCode!.Length);
    }

    [Fact]
    public async Task Throwing_verifier_counts_as_a_rejection_and_never_fails_the_call()
    {
        using var rig = Rig.Serve(deps: d => d.Verifier = ScriptedVerifier.Throwing(new InvalidOperationException("verifier bug")));
        await rig.SendAsync(Q);

        ChatResponse response = await rig.SendAsync(Q);

        Assert.Equal("answer 2", response.Text);
        ChatCacheOutcome outcome = rig.Observer.Outcomes[1];
        Assert.Equal(ChatOutcomeKind.HitRejected, outcome.Kind);
        Assert.Equal("verifier_error", outcome.RejectionCode);
        Assert.Equal("verifier", outcome.FallbackStage);
        Assert.Equal("error", outcome.FallbackReason);
        Assert.Equal(1, rig.Metrics.Sum("semdis.chat.fallbacks", ("semdis.stage", "verifier")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Hanging_verifier_times_out_within_its_deadline_even_when_it_ignores_the_token(bool honorToken)
    {
        ScriptedVerifier verifier = ScriptedVerifier.Hanging(honorToken);
        using var rig = Rig.Serve(deps: d => d.Verifier = verifier);
        await rig.SendAsync(Q);

        Task<ChatResponse> request = rig.SendAsync(Q);
        await WaitUntilAsync(() => verifier.Calls == 1);
        rig.Time.Advance(TimeSpan.FromMilliseconds(101));
        ChatResponse response = await request;

        Assert.Equal("answer 2", response.Text);
        Assert.Equal(2, rig.Inner.Calls);
        ChatCacheOutcome outcome = rig.Observer.Outcomes[1];
        Assert.Equal(ChatOutcomeKind.HitRejected, outcome.Kind);
        Assert.Equal("verifier_timeout", outcome.RejectionCode);
        Assert.Equal("verifier", outcome.FallbackStage);
        Assert.Equal("timeout", outcome.FallbackReason);
    }

    [Fact]
    public async Task Verifier_token_is_cancelled_when_the_verifier_times_out_even_if_it_ignores_it()
    {
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var verifier = new ScriptedVerifier
        {
            Script = (_, ct) =>
            {
                entered.TrySetResult(ct);
                return new ValueTask<ChatHitVerdict>(new TaskCompletionSource<ChatHitVerdict>().Task); // never answers
            },
        };
        using var rig = Rig.Serve(deps: d => d.Verifier = verifier);
        await rig.SendAsync(Q);

        Task<ChatResponse> request = rig.SendAsync(Q);
        CancellationToken token = await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        rig.Time.Advance(TimeSpan.FromMilliseconds(101));
        await request.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        // The orphaned verifier is told to stop: a verifier that honours its token (an HTTP judge, say) does not run on.
        // The token stays usable while the verifier runs: its source is released only after the verifier ends.
        Assert.True(token.IsCancellationRequested);
        Assert.True(token.WaitHandle.WaitOne(0));
        Assert.Equal("verifier_timeout", rig.Observer.Outcomes[1].RejectionCode);
    }

    [Fact]
    public async Task Verifier_token_is_cancelled_when_the_caller_cancels()
    {
        using var cts = new CancellationTokenSource();
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var verifier = new ScriptedVerifier
        {
            Script = (_, ct) =>
            {
                entered.TrySetResult(ct);
                return new ValueTask<ChatHitVerdict>(new TaskCompletionSource<ChatHitVerdict>().Task);
            },
        };
        using var rig = Rig.Serve(deps: d => d.Verifier = verifier);
        await rig.SendAsync(Q);

        Task<ChatResponse> request = rig.SendAsync(Q, cancellationToken: cts.Token);
        CancellationToken token = await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        Assert.True(token.IsCancellationRequested);
        Assert.True(token.WaitHandle.WaitOne(0));
    }

    [Fact]
    public async Task Stages_that_use_up_the_budget_skip_the_verifier_and_serve_nothing()
    {
        ScriptedVerifier verifier = ScriptedVerifier.Accepting();
        using var rig = Rig.Serve(
            o =>
            {
                // A tiny budget, with every stage deadline inside it, so the stages finish in time but use the whole budget between them.
                o.Timeouts.TotalPreProviderBudget = TimeSpan.FromMilliseconds(15);
                o.Timeouts.ScopeResolution = TimeSpan.FromMilliseconds(10);
                o.Timeouts.ExactLookup = TimeSpan.FromMilliseconds(10);
                o.Timeouts.Embedding = TimeSpan.FromMilliseconds(10);
                o.Timeouts.SemanticLookup = TimeSpan.FromMilliseconds(10);
            },
            deps: d => d.Verifier = verifier);
        await rig.SendAsync(Q);
        rig.Resolver.Resolve = (_, _) =>
        {
            rig.Time.Advance(TimeSpan.FromMilliseconds(9));
            return new ValueTask<ChatScopeResolution>(ChatScopeResolution.Resolved("tenant-A", "auth-1", "rev-1"));
        };
        rig.Store.OnFindExact = _ => rig.Time.Advance(TimeSpan.FromMilliseconds(9));

        ChatResponse response = await rig.SendAsync(Q);

        Assert.Equal(0, verifier.Calls);
        Assert.Equal("answer 2", response.Text);

        // The budget bounds the whole wait, stages included: a probe that finishes after it is discarded as a probe timeout, before any verifier runs.
        ChatCacheOutcome outcome = rig.Observer.Outcomes[1];
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, outcome.Kind);
        Assert.Equal("probe", outcome.FallbackStage);
        Assert.Equal("timeout", outcome.FallbackReason);
    }

    [Fact]
    public async Task Exhausted_budget_skips_the_verifier_and_rejects_the_hit()
    {
        // A probe that finished in time, then a budget that ran out before the verifier could start (real clocks move between the two).
        ScriptedVerifier verifier = ScriptedVerifier.Accepting();
        using var rig = Rig.Serve(deps: d => d.Verifier = verifier);
        await rig.SendAsync(Q);
        var runtime = new ChatRuntime(rig.Inner, rig.Cache, new SemdisChatDependenciesBuilder(rig) { Verifier = verifier }.Create());
        using (runtime)
        {
            PreparedChatRequest prepared = runtime.Prepare([.. Rig.Ask(Q)], Rig.Opts(), streaming: false, runtime.Settings);
            var session = new ObserveSession(runtime, prepared, TestContext.Current.CancellationToken);
            session.StartProbe();
            Assert.NotNull(await session.AwaitProbeAsync());

            ChatServedAnswer? served = await new ExposedServe(runtime).TryAsync(new NoBudgetLeft(session), prepared, TestContext.Current.CancellationToken);
            session.Emit();

            Assert.Null(served);
            Assert.Equal(0, verifier.Calls);
            ChatCacheOutcome outcome = rig.Observer.Outcomes[^1];
            Assert.Equal(ChatOutcomeKind.HitRejected, outcome.Kind);
            Assert.Equal("budget_exhausted", outcome.RejectionCode);
        }
    }

    [Fact]
    public async Task Caller_cancellation_during_verification_propagates()
    {
        using var cts = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var verifier = new ScriptedVerifier
        {
            Script = async (_, ct) =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return ChatHitVerdict.Accept;
            },
        };
        using var rig = Rig.Serve(deps: d => d.Verifier = verifier);
        await rig.SendAsync(Q);

        Task<ChatResponse> request = rig.SendAsync(Q, cancellationToken: cts.Token);
        await entered.Task;
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.Equal(1, rig.Inner.Calls);
    }

    [Fact]
    public async Task Verifier_registered_on_the_builder_is_used()
    {
        ScriptedVerifier verifier = ScriptedVerifier.Rejecting();
        using var rig = Rig.Serve(builder: b => b.UseHitVerifier(verifier));
        await rig.SendAsync(Q);

        await rig.SendAsync(Q);

        Assert.Equal(1, verifier.Calls);
        Assert.Equal(ChatOutcomeKind.HitRejected, rig.Observer.Outcomes[1].Kind);
    }

    [Fact]
    public async Task Base_class_rejects_a_candidate_without_a_request()
    {
        ScriptedVerifier verifier = ScriptedVerifier.Accepting();

        await Assert.ThrowsAsync<ArgumentException>(async () => await verifier.VerifyAsync(default, TestContext.Current.CancellationToken));

        Assert.Equal(0, verifier.Calls);
    }

    private sealed class ExposedServe(IChatRuntime rt) : ServeChatHandler(rt)
    {
        public ValueTask<ChatServedAnswer?> TryAsync(IObserveSession session, PreparedChatRequest prepared, CancellationToken cancellationToken) => TryServeAsync(session, prepared, cancellationToken);
    }

    /// <summary>A real session whose pre-provider budget is already used up.</summary>
    private sealed class NoBudgetLeft(ObserveSession inner) : IObserveSession
    {
        public ChatProviderResult ProviderResult => inner.ProviderResult;

        public Exception? ProviderError => inner.ProviderError;

        public long? InputTokens { get => inner.InputTokens; set => inner.InputTokens = value; }

        public long? OutputTokens { get => inner.OutputTokens; set => inner.OutputTokens = value; }

        public string? ResponseModelId { get => inner.ResponseModelId; set => inner.ResponseModelId = value; }

        public bool Eligible => inner.Eligible;

        public bool Emitted => inner.Emitted;

        public ChatProbe? Probe => inner.Probe;

        public void StartProbe() => inner.StartProbe();

        public ValueTask BeforeProviderAsync() => inner.BeforeProviderAsync();

        public ValueTask<ChatProbe?> AwaitProbeAsync() => inner.AwaitProbeAsync();

        public TimeSpan RemainingPreProviderBudget() => TimeSpan.Zero;

        public void MarkServed() => inner.MarkServed();

        public void MarkHitRejected(string code, string? fallbackReason, string? fallbackStage = null) => inner.MarkHitRejected(code, fallbackReason, fallbackStage);

        public void AdmissionFailed(Exception exception) => inner.AdmissionFailed(exception);

        public void ProviderStarting() => inner.ProviderStarting();

        public void ProviderSucceeded() => inner.ProviderSucceeded();

        public void ProviderFailed(Exception exception) => inner.ProviderFailed(exception);

        public void ProviderAbandonedIfStarted() => inner.ProviderAbandonedIfStarted();

        public ValueTask AfterProviderAsync() => inner.AfterProviderAsync();

        public ValueTask AdmitAsync(ChatAdmissionCandidate candidate, Func<CachedResponse> answer) => inner.AdmitAsync(candidate, answer);

        public ValueTask AbandonAsync() => inner.AbandonAsync();

        public ValueTask FailAsync(Exception exception) => inner.FailAsync(exception);

        public void Emit() => inner.Emit();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 1000 && !condition(); i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }
}
