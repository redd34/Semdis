using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Runtime;

namespace Semdis.Extensions.AI.Tests;

/// <summary>
/// The store stages against a store that really goes asynchronous, the way a database does: each stage's token is cancelled at that stage's deadline,
/// the caller stays bounded when the store ignores its token, a late fault is observed, and every outcome is classified as what it is.
/// </summary>
public sealed class StoreDeadlineTests
{
    private const string Q = "how do i return an item";
    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(10);

    public static TheoryData<string> Modes => ["observe", "sequential", "serve", "serve_stream"];

    public static TheoryData<string, string> StagesAndModes
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (string call in (string[])["version", "exact", "similar"])
            {
                foreach (string mode in (string[])["observe", "sequential", "serve", "serve_stream"])
                {
                    data.Add(call, mode);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(StagesAndModes))]
    public async Task Store_that_honours_its_token_is_cancelled_at_the_stage_deadline_and_the_stage_times_out(string name, string mode)
    {
        StoreCall call = CallOf(name);
        using Rig rig = RigFor(mode);
        int before = await SeedAsync(rig, call, mode);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Store.Gate = (c, ct) => c == call ? new ValueTask(HangAsync(entered, ct)) : default;

        Task<string> request = AskAsync(rig, mode);
        await entered.Task.WaitAsync(s_wait, TestContext.Current.CancellationToken);
        DateTimeOffset started = rig.Time.GetUtcNow();
        Assert.False(rig.Store.TokenOf(call).IsCancellationRequested);
        string text = await StepUntilAsync(rig, request);

        Assert.True(rig.Store.TokenOf(call).IsCancellationRequested, "the database call was not told to stop at the stage deadline");
        Assert.True(rig.Time.GetUtcNow() - started >= DeadlineOf(call), "the stage gave up before its deadline");
        AssertStageTimedOut(rig, call, text, before);
    }

    [Theory]
    [MemberData(nameof(StagesAndModes))]
    public async Task Store_that_ignores_its_token_still_bounds_the_caller_and_its_late_fault_is_observed(string name, string mode)
    {
        StoreCall call = CallOf(name);
        using Rig rig = RigFor(mode);
        int before = await SeedAsync(rig, call, mode);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string marker = "orphan-" + Guid.NewGuid().ToString("N");
        rig.Store.Gate = (c, _) => c == call ? new ValueTask(EnterAsync(entered, never.Task)) : default;
        string text = string.Empty;
        CancellationToken token = default;

        await FailureIsolationTests.AssertNoUnobservedAsync(marker, () => never.Task.IsCompleted, async () =>
        {
            Task<string> request = AskAsync(rig, mode);
            await entered.Task.WaitAsync(s_wait, TestContext.Current.CancellationToken);
            text = await StepUntilAsync(rig, request);

            token = rig.Store.TokenOf(call);
            Assert.True(token.IsCancellationRequested);
            Assert.False(IsReleased(token), "the token was released while the abandoned call could still read it");
            never.SetException(new InvalidOperationException(marker)); // the abandoned call fails after nobody waits for it
        });

        await FailureIsolationTests.WaitUntilAsync(() => IsReleased(token)); // released once the abandoned call ended
        AssertStageTimedOut(rig, call, text, before);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Store_that_completes_asynchronously_in_time_is_used_as_usual(string mode)
    {
        using Rig rig = RigFor(mode);
        rig.Store.Gate = static async (_, _) => await Task.Yield(); // every call really goes asynchronous

        await AskAsync(rig, mode);
        string text = await AskAsync(rig, mode);

        bool serve = mode.StartsWith("serve", StringComparison.Ordinal);
        Assert.Equal(serve ? "answer 1" : "answer 2", text);
        Assert.Equal(serve ? 1 : 2, rig.Inner.Calls);
        Assert.Equal(ChatAdmissionResult.Stored, rig.Observer.Outcomes[0].Admission);
        Assert.Equal(serve ? ChatOutcomeKind.ServedExact : ChatOutcomeKind.WouldHitExact, rig.Observer.Outcomes[1].Kind);
        Assert.All(rig.Observer.Outcomes, o => Assert.Null(o.FallbackStage));
    }

    [Theory]
    [InlineData("version", "sync")]
    [InlineData("version", "faulted")]
    [InlineData("version", "own_cancel")]
    [InlineData("exact", "sync")]
    [InlineData("exact", "faulted")]
    [InlineData("exact", "own_cancel")]
    [InlineData("similar", "sync")]
    [InlineData("similar", "faulted")]
    [InlineData("similar", "own_cancel")]
    public async Task Store_failure_is_a_store_error_and_the_provider_answers(string name, string how)
    {
        StoreCall call = CallOf(name);
        using Rig rig = Rig.Create();
        var boom = new InvalidOperationException("store down");
        rig.Store.Gate = (c, _) => c != call ? default : how switch
        {
            "sync" => throw boom,
            "faulted" => ValueTask.FromException(boom),
            _ => ValueTask.FromCanceled(new CancellationToken(canceled: true)), // the store's own cancellation, not ours and not the caller's
        };

        ChatResponse response = await rig.SendAsync(Q);

        Assert.Same(rig.Inner.LastResponse, response);
        Assert.Equal(1, rig.Inner.Calls);
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, outcome.Kind);
        Assert.Null(outcome.BypassReason); // a store failure is never reported as a scope failure
        Assert.Equal(StageOf(call), outcome.FallbackStage);
        Assert.Equal("error", outcome.FallbackReason);
        Assert.Equal(1.0, rig.Metrics.Sum("semdis.chat.fallbacks", (ChatTags.Stage, StageOf(call)), (ChatTags.Reason, "error")));
        Assert.Equal(0, rig.Store.StoreCalls);
    }

    [Theory]
    [InlineData("version", "sequential")]
    [InlineData("version", "serve")]
    [InlineData("exact", "sequential")]
    [InlineData("exact", "serve")]
    [InlineData("exact", "serve_stream")]
    [InlineData("similar", "serve")]
    public async Task Caller_cancelling_during_a_store_call_propagates_as_a_caller_cancellation(string name, string mode)
    {
        StoreCall call = CallOf(name);
        using Rig rig = RigFor(mode);
        int before = await SeedAsync(rig, call, mode);
        using var cts = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Store.Gate = (c, ct) => c == call ? new ValueTask(HangAsync(entered, ct)) : default;

        Task<string> request = AskAsync(rig, mode, cts.Token);
        await entered.Task.WaitAsync(s_wait, TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(s_wait, TestContext.Current.CancellationToken));

        Assert.Equal(before, rig.Inner.Calls); // the provider is never called for a caller that left
        Assert.True(rig.Store.TokenOf(call).IsCancellationRequested);
        ChatCacheOutcome outcome = rig.Observer.Outcomes[^1];
        Assert.Equal(ChatProviderResult.NotCalled, outcome.ProviderResult);
        Assert.Equal("probe", outcome.FallbackStage);
        Assert.Equal("abandoned", outcome.FallbackReason);
        Assert.Equal(0.0, rig.Metrics.Sum("semdis.chat.fallbacks", (ChatTags.Stage, StageOf(call)))); // neither a timeout nor an error of the stage
    }

    [Theory]
    [InlineData("version")]
    [InlineData("exact")]
    [InlineData("similar")]
    public async Task Probe_abandoned_during_a_store_call_is_reported_as_abandoned(string name)
    {
        StoreCall call = CallOf(name);
        var runner = new SignallingRunner();
        using Rig rig = Rig.Create(deps: d => d.ProbeRunner = runner);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var boom = new InvalidOperationException("provider down");
        rig.Store.Gate = (c, ct) => c == call ? new ValueTask(HangAsync(entered, ct)) : default;
        rig.Inner.BeforeResponse = async (_, _) => await entered.Task; // the provider fails while the store call still runs
        rig.Inner.Throw = boom;

        InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.SendAsync(Q).WaitAsync(s_wait, TestContext.Current.CancellationToken));
        ChatProbe probe = await runner.Finished.Task.WaitAsync(s_wait, TestContext.Current.CancellationToken);

        Assert.Same(boom, thrown);
        Assert.True(rig.Store.TokenOf(call).IsCancellationRequested);
        Assert.Equal("probe", probe.FallbackStage);
        Assert.Equal("abandoned", probe.FallbackReason);
        Assert.False(probe.CallerCanceled);
        Assert.Equal(0.0, rig.Metrics.Sum("semdis.chat.fallbacks", (ChatTags.Stage, StageOf(call))));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Admission_write_that_honours_its_token_is_cancelled_at_the_admission_deadline(string mode)
    {
        using Rig rig = RigFor(mode);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Store.Gate = (c, ct) => c == StoreCall.TryStore ? new ValueTask(HangAsync(entered, ct)) : default;

        Task<string> request = AskAsync(rig, mode);
        await entered.Task.WaitAsync(s_wait, TestContext.Current.CancellationToken);
        rig.Time.Advance(TimeSpan.FromMilliseconds(101)); // the admission deadline is 100 ms
        string text = await request.WaitAsync(s_wait, TestContext.Current.CancellationToken);

        Assert.Equal("answer 1", text); // the provider's answer, unchanged
        Assert.True(rig.Store.TokenOf(StoreCall.TryStore).IsCancellationRequested, "the abandoned database write was not told to stop");
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(ChatAdmissionResult.TimedOut, outcome.Admission);
        Assert.Equal("admission", outcome.FallbackStage);
        Assert.Equal("timeout", outcome.FallbackReason);
        Assert.Equal(ChatProviderResult.Succeeded, outcome.ProviderResult);
    }

    [Fact]
    public async Task Admission_write_that_ignores_its_token_never_holds_the_response_and_its_late_fault_is_observed()
    {
        using Rig rig = Rig.Create();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string marker = "orphan-" + Guid.NewGuid().ToString("N");
        rig.Store.Gate = (c, _) => c == StoreCall.TryStore ? new ValueTask(EnterAsync(entered, never.Task)) : default;
        CancellationToken token = default;

        await FailureIsolationTests.AssertNoUnobservedAsync(marker, () => never.Task.IsCompleted, async () =>
        {
            Task<ChatResponse> request = rig.SendAsync(Q);
            await entered.Task.WaitAsync(s_wait, TestContext.Current.CancellationToken);
            ChatResponse response = await StepUntilAsync(rig, request);

            Assert.Same(rig.Inner.LastResponse, response);
            token = rig.Store.TokenOf(StoreCall.TryStore);
            Assert.True(token.IsCancellationRequested);
            Assert.False(IsReleased(token));
            never.SetException(new InvalidOperationException(marker));
        });

        await FailureIsolationTests.WaitUntilAsync(() => IsReleased(token));
        Assert.Equal(ChatAdmissionResult.TimedOut, rig.Observer.Single.Admission);
    }

    [Fact]
    public async Task Degraded_scope_version_failure_is_a_store_error()
    {
        using Rig rig = Rig.Create();
        var hanging = new HangingCache(rig.Cache) { BeforeVersion = _ => ValueTask.FromException(new InvalidOperationException("store down")) };
        rig.Client.Dispose();
        using var client = new SemdisChatClient(rig.Inner, hanging, new SemdisChatDependenciesBuilder(rig).Create());

        ChatResponse response = await client.GetResponseAsync(Rig.Ask(Q), Rig.Opts(), TestContext.Current.CancellationToken);

        Assert.Same(rig.Inner.LastResponse, response);
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, outcome.Kind);
        Assert.Null(outcome.BypassReason);
        Assert.Equal("exact", outcome.FallbackStage);
        Assert.Equal("error", outcome.FallbackReason);
    }

    [Fact]
    public async Task Degraded_scope_version_read_is_cancelled_at_the_lookup_deadline()
    {
        using Rig rig = Rig.Create(o => o.ConcurrentProbe = false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        var hanging = new HangingCache(rig.Cache)
        {
            BeforeVersion = ct =>
            {
                token = ct;
                return new ValueTask(HangAsync(entered, ct));
            },
        };
        rig.Client.Dispose();
        using var client = new SemdisChatClient(rig.Inner, hanging, new SemdisChatDependenciesBuilder(rig).Create());

        Task<ChatResponse> request = client.GetResponseAsync(Rig.Ask(Q), Rig.Opts(), TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(s_wait, TestContext.Current.CancellationToken);
        rig.Time.Advance(TimeSpan.FromMilliseconds(376)); // the degraded path has one combined deadline: 25 + 300 + 50 ms
        ChatResponse response = await request.WaitAsync(s_wait, TestContext.Current.CancellationToken);

        Assert.Same(rig.Inner.LastResponse, response);
        Assert.True(token.IsCancellationRequested);
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, outcome.Kind);
        Assert.Equal("exact", outcome.FallbackStage);
        Assert.Equal("timeout", outcome.FallbackReason);
    }

    [Fact]
    public async Task Degraded_cache_that_ignores_its_token_times_out_at_the_lookup_deadline_and_the_probe_ends()
    {
        var runner = new SignallingRunner();
        using Rig rig = Rig.Create(o => o.ConcurrentProbe = false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string marker = "orphan-" + Guid.NewGuid().ToString("N");
        CancellationToken token = default;
        using SemdisChatClient client = DegradedClient(rig, runner, entered, never.Task, ct => token = ct);
        ChatResponse response = null!;
        ChatProbe probe = null!;

        await FailureIsolationTests.AssertNoUnobservedAsync(marker, () => never.Task.IsCompleted, async () =>
        {
            Task<ChatResponse> request = client.GetResponseAsync(Rig.Ask(Q), Rig.Opts(), TestContext.Current.CancellationToken);
            await entered.Task.WaitAsync(s_wait, TestContext.Current.CancellationToken);
            rig.Time.Advance(TimeSpan.FromMilliseconds(376)); // the degraded path has one combined deadline: 25 + 300 + 50 ms, inside the 400 ms budget
            response = await request.WaitAsync(s_wait, TestContext.Current.CancellationToken);
            probe = await runner.Finished.Task.WaitAsync(s_wait, TestContext.Current.CancellationToken);

            Assert.True(token.IsCancellationRequested, "the abandoned cache call was not told to stop");
            Assert.False(IsReleased(token), "the token was released while the abandoned call could still read it");
            never.SetException(new InvalidOperationException(marker)); // the abandoned call fails after nobody waits for it
        });

        Assert.Same(rig.Inner.LastResponse, response);
        Assert.Equal("exact", probe.FallbackStage);
        Assert.Equal("timeout", probe.FallbackReason);
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, outcome.Kind);
        Assert.Equal("exact", outcome.FallbackStage);
        Assert.Equal("timeout", outcome.FallbackReason);
        Assert.Equal(1.0, rig.Metrics.Sum("semdis.chat.fallbacks", (ChatTags.Stage, "exact"), (ChatTags.Reason, "timeout")));
        await FailureIsolationTests.WaitUntilAsync(() => IsReleased(token));
        await FailureIsolationTests.WaitUntilAsync(() => runner.Released); // the probe's registration on the caller's token is gone
    }

    [Fact]
    public async Task Degraded_probe_given_up_while_a_token_ignoring_cache_hangs_still_ends_as_abandoned()
    {
        var runner = new SignallingRunner();
        using Rig rig = Rig.Create();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        using SemdisChatClient client = DegradedClient(rig, runner, entered, never.Task, ct => token = ct);

        Task<ChatResponse> request = client.GetResponseAsync(Rig.Ask(Q), Rig.Opts(), TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(s_wait, TestContext.Current.CancellationToken);
        ChatResponse response = await StepUntilAsync(rig, request); // the provider answers and the 100 ms post-provider wait gives up on the probe
        ChatProbe probe = await runner.Finished.Task.WaitAsync(s_wait, TestContext.Current.CancellationToken);

        Assert.Same(rig.Inner.LastResponse, response);
        Assert.True(token.IsCancellationRequested);
        Assert.Equal("probe", probe.FallbackStage);
        Assert.Equal("abandoned", probe.FallbackReason);
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal("probe", outcome.FallbackStage);
        Assert.Equal("timeout", outcome.FallbackReason);
        Assert.Equal(0.0, rig.Metrics.Sum("semdis.chat.fallbacks", (ChatTags.Stage, "exact")));
        await FailureIsolationTests.WaitUntilAsync(() => runner.Released);
        never.SetResult();
    }

    [Theory]
    [InlineData("engine")]
    [InlineData("degraded")]
    public async Task Caller_cancelling_during_an_admission_write_that_never_returns_cancels_the_write(string path)
    {
        using Rig rig = Rig.Create();
        using var cts = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        HangingCache? hanging = null;
        SemdisChatClient? degraded = null;
        if (path == "engine")
        {
            rig.Store.Gate = (c, _) => c == StoreCall.TryStore ? new ValueTask(EnterAsync(entered, new TaskCompletionSource().Task)) : default;
        }
        else
        {
            hanging = new HangingCache(rig.Cache); // SetAsync ignores its token and never returns
            rig.Client.Dispose();
            degraded = new SemdisChatClient(rig.Inner, hanging, new SemdisChatDependenciesBuilder(rig).Create());
        }

        using SemdisChatClient? owned = degraded;
        SemdisChatClient client = degraded ?? rig.Client;
        Task<ChatResponse> request = client.GetResponseAsync(Rig.Ask(Q), Rig.Opts(), cts.Token);
        await (hanging?.Entered.Task ?? entered.Task).WaitAsync(s_wait, TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(s_wait, TestContext.Current.CancellationToken));
        CancellationToken token = hanging?.LastSetToken ?? rig.Store.TokenOf(StoreCall.TryStore);

        await FailureIsolationTests.WaitUntilAsync(() => token.IsCancellationRequested); // told to stop, though its token is not linked to the caller's
        Assert.False(IsReleased(token), "the token was released while the abandoned call could still read it");
        Assert.Equal(1, rig.Inner.Calls);
    }

    [Fact]
    public async Task Admission_write_that_never_returns_leaves_nothing_on_a_long_lived_caller_token()
    {
        using Rig rig = Rig.Create();
        using var cts = new CancellationTokenSource(); // the caller's token outlives the request and is never cancelled
        var hanging = new HangingCache(rig.Cache);
        rig.Client.Dispose();
        using var client = new SemdisChatClient(rig.Inner, hanging, new SemdisChatDependenciesBuilder(rig).Create());

        WeakReference write = await AbandonWriteAsync(rig, client, hanging, cts.Token);
        await FailureIsolationTests.CollectUntilGoneAsync(write);

        // Only the abandoned write, which nothing references any more, could keep its token source alive. A link to the caller's token would keep it
        // alive for as long as the caller's token lives, one per request.
        Assert.False(write.IsAlive, "the abandoned write's token source is still reachable from the caller's token");
        Assert.False(cts.IsCancellationRequested);
    }

    [Theory]
    [InlineData("engine")]
    [InlineData("degraded")]
    public async Task Admission_write_that_never_returns_is_cancelled_at_its_deadline_without_the_callers_token(string path)
    {
        using Rig rig = Rig.Create();
        using var cts = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        HangingCache? hanging = null;
        SemdisChatClient? degraded = null;
        if (path == "engine")
        {
            rig.Store.Gate = (c, _) => c == StoreCall.TryStore ? new ValueTask(EnterAsync(entered, new TaskCompletionSource().Task)) : default;
        }
        else
        {
            hanging = new HangingCache(rig.Cache);
            rig.Client.Dispose();
            degraded = new SemdisChatClient(rig.Inner, hanging, new SemdisChatDependenciesBuilder(rig).Create());
        }

        using SemdisChatClient? owned = degraded;
        SemdisChatClient client = degraded ?? rig.Client;
        Task<ChatResponse> request = client.GetResponseAsync(Rig.Ask(Q), Rig.Opts(), cts.Token);
        await (hanging?.Entered.Task ?? entered.Task).WaitAsync(s_wait, TestContext.Current.CancellationToken);
        rig.Time.Advance(TimeSpan.FromMilliseconds(101)); // the admission deadline is 100 ms
        ChatResponse response = await request.WaitAsync(s_wait, TestContext.Current.CancellationToken);
        CancellationToken token = hanging?.LastSetToken ?? rig.Store.TokenOf(StoreCall.TryStore);

        Assert.Same(rig.Inner.LastResponse, response);
        Assert.True(token.IsCancellationRequested, "the abandoned write was not told to stop");
        Assert.False(cts.IsCancellationRequested);
        Assert.False(IsReleased(token));
        Assert.Equal(ChatAdmissionResult.TimedOut, rig.Observer.Single.Admission);
        await cts.CancelAsync(); // a caller that cancels its long-lived token later is not affected
        Assert.Equal(ChatAdmissionResult.TimedOut, rig.Observer.Single.Admission);
    }

    private static SemdisChatClient DegradedClient(Rig rig, SignallingRunner runner, TaskCompletionSource entered, Task never, Action<CancellationToken> seen)
    {
        // A cache with no engine (the degraded path) whose scope version read ignores its token and never returns.
        var hanging = new HangingCache(rig.Cache)
        {
            BeforeVersion = ct =>
            {
                seen(ct);
                return new ValueTask(EnterAsync(entered, never));
            },
        };
        rig.Client.Dispose();
        return new SemdisChatClient(rig.Inner, hanging, new SemdisChatDependenciesBuilder(rig) { ProbeRunner = runner }.Create());
    }

    // Times the admission write out, then drops every reference the test holds to it. Returns a weak reference to its token source's wait handle.
    private static async Task<WeakReference> AbandonWriteAsync(Rig rig, SemdisChatClient client, HangingCache hanging, CancellationToken callerToken)
    {
        Task<ChatResponse> request = client.GetResponseAsync(Rig.Ask(Q), Rig.Opts(), callerToken);
        await hanging.Entered.Task.WaitAsync(s_wait, TestContext.Current.CancellationToken);
        rig.Time.Advance(TimeSpan.FromMilliseconds(101)); // the admission deadline is 100 ms
        await request.WaitAsync(s_wait, TestContext.Current.CancellationToken);
        Assert.Equal(ChatAdmissionResult.TimedOut, rig.Observer.Single.Admission);

        var write = new WeakReference(hanging.LastSetToken.WaitHandle);
        hanging.LastSetToken = default;
        hanging.SetResult = Task.FromResult<CacheEntry?>(null); // the never-ending write is now referenced only by its own continuations
        return write;
    }

    private static Rig RigFor(string mode) => mode switch
    {
        "observe" => Rig.Create(),
        "sequential" => Rig.Create(o => o.ConcurrentProbe = false),
        "serve" or "serve_stream" => Rig.Serve(),
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
    };

    private static async Task<string> AskAsync(Rig rig, string mode, CancellationToken? cancellationToken = null) =>
        mode == "serve_stream"
            ? string.Concat((await rig.StreamAsync(Q, cancellationToken: cancellationToken)).Select(u => u.Text))
            : (await rig.SendAsync(Q, cancellationToken: cancellationToken)).Text;

    // Before a version or exact stage test an answer is stored, so the late stage is the only thing that keeps it from being served or counted as a hit.
    // A semantic stage needs an exact miss, so it runs on an empty cache. Returns the provider calls so far.
    private static async Task<int> SeedAsync(Rig rig, StoreCall call, string mode)
    {
        if (call != StoreCall.Similar)
        {
            await AskAsync(rig, mode);
            Assert.Equal(ChatAdmissionResult.Stored, rig.Observer.Single.Admission);
        }

        return rig.Inner.Calls;
    }

    private static void AssertStageTimedOut(Rig rig, StoreCall call, string text, int before)
    {
        string stage = StageOf(call);
        Assert.Equal("answer " + (before + 1), text); // the provider answered, exactly once
        Assert.Equal(before + 1, rig.Inner.Calls);
        ChatCacheOutcome outcome = rig.Observer.Outcomes[^1];
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, outcome.Kind);
        Assert.Equal(stage, outcome.FallbackStage);
        Assert.Equal("timeout", outcome.FallbackReason);
        Assert.Equal(ChatAdmissionResult.NotApplicable, outcome.Admission);
        Assert.Equal(1.0, rig.Metrics.Sum("semdis.chat.fallbacks", (ChatTags.Stage, stage), (ChatTags.Reason, "timeout")));
        Assert.Equal(0.0, rig.Metrics.Sum("semdis.chat.fallbacks", (ChatTags.Stage, "probe")));
        Assert.Contains(rig.Metrics.Of("semdis.chat.lookup.duration"), m => m.Tag(ChatTags.Stage) == stage && m.Tag(ChatTags.Status) == "timeout");
    }

    private static StoreCall CallOf(string name) => name switch
    {
        "version" => StoreCall.Version,
        "exact" => StoreCall.Exact,
        "similar" => StoreCall.Similar,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    // The scope version is read inside the exact stage, before the lookup, under the same deadline.
    private static string StageOf(StoreCall call) => call == StoreCall.Similar ? "semantic" : "exact";

    private static TimeSpan DeadlineOf(StoreCall call) => TimeSpan.FromMilliseconds(call == StoreCall.Similar ? 50 : 25);

    // Moves the fake clock a millisecond at a time until the request ends. A stage arms its timer only once the store call went asynchronous, so a single
    // large step taken just before the timer is armed would leave it waiting for good; with small steps it is late by a step at most.
    private static async Task<T> StepUntilAsync<T>(Rig rig, Task<T> request)
    {
        for (int i = 0; i < 1000 && !request.IsCompleted; i++)
        {
            rig.Time.Advance(TimeSpan.FromMilliseconds(1));
            await Task.Delay(1, TestContext.Current.CancellationToken); // lets the middleware's continuations run between steps
        }

        return await request.WaitAsync(s_wait, TestContext.Current.CancellationToken);
    }

    private static async Task HangAsync(TaskCompletionSource entered, CancellationToken cancellationToken)
    {
        entered.TrySetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
    }

    private static async Task EnterAsync(TaskCompletionSource entered, Task never)
    {
        entered.TrySetResult();
        await never.ConfigureAwait(false);
    }

    private static bool IsReleased(CancellationToken token)
    {
        try
        {
            _ = token.WaitHandle;
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }
}
