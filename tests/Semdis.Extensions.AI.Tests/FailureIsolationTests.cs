using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Semdis.Extensions.AI.Tests;

public sealed class FailureIsolationTests
{
    private const string Q = "how do i return an item";

    public static TheoryData<string> Rows =>
    [
        "resolver_throws", "rule_throws", "policy_throws", "fingerprinter_throws", "contributor_throws", "exact_throws", "embedder_throws",
        "wrong_dimension", "semantic_throws", "trystore_throws", "trystore_slow", "admission_policy_throws",
    ];

    [Theory]
    [MemberData(nameof(Rows))]
    public async Task Cache_side_failures_fall_back_without_touching_the_response(string row)
    {
        var boom = new InvalidOperationException("cache side failure");
        (string stage, string reason, ChatOutcomeKind kind) = Setup(row, out Rig rig, boom);
        using Rig _ = rig;

        ChatResponse response = await rig.SendAsync(Q);

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Same(rig.Inner.LastResponse, response);
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(kind, outcome.Kind);
        Assert.Equal(stage, outcome.FallbackStage);
        Assert.Equal(reason, outcome.FallbackReason);
        Assert.Equal(1.0, rig.Metrics.Sum("semdis.chat.fallbacks", (ChatTags.Stage, stage), (ChatTags.Reason, reason)));
    }

    [Fact]
    public async Task Embedder_hanging_past_its_deadline_times_out_without_an_error()
    {
        using var rig = Rig.Create(o => o.ConcurrentProbe = false); // sequential, so the stage deadline (300 ms) is what fires, not the post-provider wait
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Embedder.Before = async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };

        Task<ChatResponse> request = rig.SendAsync(Q);
        await entered.Task;
        rig.Time.Advance(TimeSpan.FromMilliseconds(301));
        await request;

        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, outcome.Kind);
        Assert.Equal("embedding", outcome.FallbackStage);
        Assert.Equal("timeout", outcome.FallbackReason);
        Assert.Equal(0, rig.Store.StoreCalls);
        Assert.Equal(1, rig.Inner.Calls);
    }

    [Fact]
    public async Task Slow_synchronous_lookup_is_flagged_and_result_discarded()
    {
        using var rig = Rig.Create();
        await rig.SendAsync(Q);
        rig.Store.OnFindExact = _ => rig.Time.Advance(TimeSpan.FromMilliseconds(30)); // the exact lookup deadline is 25 ms

        await rig.SendAsync(Q);

        ChatCacheOutcome second = rig.Observer.Outcomes[1];
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, second.Kind); // it would have been an exact hit, but the late result is dropped
        Assert.Equal("exact", second.FallbackStage);
        Assert.Contains(rig.Logs.GetSnapshot(), r => r.Id.Id == 2008);
    }

    [Fact]
    public async Task Probe_slower_than_MaxPostProviderWait_is_abandoned_with_no_admission_and_bounded_delay()
    {
        using var rig = Rig.Create();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Embedder.Before = async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };
        DateTimeOffset start = rig.Time.GetUtcNow();

        Task<ChatResponse> request = rig.SendAsync(Q);
        await entered.Task;
        rig.Time.Advance(TimeSpan.FromMilliseconds(101));
        await request;

        Assert.True(rig.Time.GetUtcNow() - start < TimeSpan.FromMilliseconds(200));
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal("probe", outcome.FallbackStage);
        Assert.Equal("timeout", outcome.FallbackReason);
        Assert.Equal(0, rig.Store.StoreCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // ObserveEmbedding no longer than Embedding: the short deadline, as in every other mode
    public async Task Observe_waits_for_a_slow_embedder_only_while_the_provider_is_running(bool longer)
    {
        using var rig = Rig.Create(o =>
        {
            if (!longer)
            {
                o.Timeouts.ObserveEmbedding = o.Timeouts.Embedding;
            }
        });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var embedded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Embedder.Before = async (_, ct) =>
        {
            Task slow = Task.Delay(TimeSpan.FromMilliseconds(800), rig.Time, ct);
            entered.TrySetResult();
            try
            {
                await slow;
            }
            finally
            {
                embedded.TrySetResult();
            }
        };
        rig.Inner.BeforeResponse = (_, _) => answer.Task;

        Task<ChatResponse> request = rig.SendAsync(Q);
        await entered.Task;
        rig.Time.Advance(TimeSpan.FromMilliseconds(800));
        await embedded.Task;
        answer.SetResult();
        await request;

        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(longer ? ChatOutcomeKind.WouldMiss : ChatOutcomeKind.CacheUnavailable, outcome.Kind);
        Assert.Equal(longer ? ChatAdmissionResult.Stored : ChatAdmissionResult.NotApplicable, outcome.Admission);
        Assert.Equal(longer ? null : "embedding", outcome.FallbackStage);
        Assert.Equal(1, rig.Inner.Calls);
    }

    [Fact]
    public async Task Sequential_total_budget_caps_the_probe_before_the_provider_call()
    {
        using var rig = Rig.Create(o =>
        {
            o.ConcurrentProbe = false;
            o.Timeouts.TotalPreProviderBudget = TimeSpan.FromMilliseconds(300);
        });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Embedder.Before = async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };

        Task<ChatResponse> request = rig.SendAsync(Q);
        await entered.Task;
        Assert.Equal(0, rig.Inner.Calls); // sequential: the provider waits for the probe
        rig.Time.Advance(TimeSpan.FromMilliseconds(301));
        await request;

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, rig.Observer.Single.Kind);
    }

    [Fact]
    public async Task Concurrent_and_sequential_probe_give_same_outcomes()
    {
        var kinds = new List<ChatOutcomeKind[]>();
        foreach (bool concurrent in new[] { true, false })
        {
            using var rig = Rig.Create(o => o.ConcurrentProbe = concurrent);
            await rig.SendAsync(Q);
            await rig.SendAsync(Q);
            await rig.SendAsync("return an item how do i");
            await rig.SendAsync("something entirely unrelated to returns");
            kinds.Add([.. rig.Observer.Outcomes.Select(o => o.Kind)]);
        }

        Assert.Equal(kinds[0], kinds[1]);
        Assert.Equal([ChatOutcomeKind.WouldMiss, ChatOutcomeKind.WouldHitExact, ChatOutcomeKind.WouldHitSemantic], kinds[0].Take(3));
    }

    [Fact]
    public async Task Observer_exception_swallowed_counted_and_logged()
    {
        using var rig = Rig.Create();
        rig.Observer.Throw = new InvalidOperationException("observer bug");

        ChatResponse response = await rig.SendAsync(Q);

        Assert.Same(rig.Inner.LastResponse, response);
        Assert.Equal(1.0, rig.Metrics.Sum("semdis.chat.observer.errors"));
        Assert.Contains(rig.Logs.GetSnapshot(), r => r.Id.Id == 2011 && r.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task Observer_receives_exactly_one_outcome_per_request()
    {
        using var rig = Rig.Create();
        using var cts = new CancellationTokenSource();
        await rig.SendAsync(Q); // miss
        await rig.SendAsync(Q); // hit
        await rig.SendAsync(Q, Rig.Opts(temperature: 0.9f)); // bypass
        rig.Embedder.Throw = new InvalidOperationException("x");
        await rig.SendAsync("another question entirely"); // fallback
        rig.Inner.Throw = new InvalidOperationException("provider");
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.SendAsync(Q)); // provider failure
        rig.Inner.Throw = null;
        rig.Inner.BeforeResponse = async (_, ct) =>
        {
            await cts.CancelAsync();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.SendAsync(Q, cancellationToken: cts.Token)); // cancel

        Assert.Equal(6, rig.Observer.Outcomes.Count);
    }

    [Fact]
    public async Task Bad_options_reload_keeps_last_known_good_counter_incremented_no_throw()
    {
        using var rig = Rig.Create();
        var bad = new SemdisChatOptions { MaxTemperature = 9f, Mode = SemdisChatMode.Bypass };

        rig.Options.Set(bad, rig.Name);
        await rig.SendAsync(Q);

        Assert.Equal(1.0, rig.Metrics.Sum("semdis.chat.config.reload.failures"));
        Assert.Contains(rig.Logs.GetSnapshot(), r => r.Id.Id == 2010);
        Assert.Single(rig.Observer.Outcomes); // still observing with the last good options
        rig.Options.ThrowOnGet = new InvalidOperationException("binder");
        rig.Options.Set(new SemdisChatOptions(), rig.Name);
        Assert.Equal(2.0, rig.Metrics.Sum("semdis.chat.config.reload.failures"));
    }

    [Fact]
    public async Task Mode_switch_live_applies_to_next_request_inflight_keeps_snapshot_and_admission_rechecks_mode()
    {
        using var rig = Rig.Create();
        rig.Inner.BeforeResponse = (_, _) =>
        {
            rig.Options.Set(new SemdisChatOptions { Mode = SemdisChatMode.Bypass }, rig.Name);
            return Task.CompletedTask;
        };

        await rig.SendAsync(Q);

        ChatCacheOutcome inFlight = rig.Observer.Single;
        Assert.Equal(SemdisChatMode.Observe, inFlight.Mode);
        Assert.Equal(ChatAdmissionResult.SkippedModeChanged, inFlight.Admission);
        Assert.Equal(0, rig.Store.StoreCalls);
        Assert.Contains(rig.Logs.GetSnapshot(), r => r.Id.Id == 2002);

        rig.Inner.BeforeResponse = null;
        await rig.SendAsync(Q);

        Assert.Single(rig.Observer.Outcomes); // the next request is a transparent pass-through
        Assert.Equal(2, rig.Inner.Calls);
        rig.Options.Set(new SemdisChatOptions(), rig.Name);
        await rig.SendAsync(Q);
        Assert.Equal(2, rig.Observer.Outcomes.Count);
    }

    [Fact]
    public async Task Log_throttle_suppresses_repeats_but_metrics_count_all()
    {
        using var rig = Rig.Create();
        rig.Resolver.Resolve = (_, _) => throw new InvalidOperationException("resolver down");

        for (int i = 0; i < 5; i++)
        {
            await rig.SendAsync(Q);
        }

        Assert.Single(rig.Logs.GetSnapshot(), r => r.Id.Id == 2005);
        Assert.Equal(5.0, rig.Metrics.Sum("semdis.chat.fallbacks", (ChatTags.Stage, "scope")));
        rig.Time.Advance(TimeSpan.FromSeconds(31));
        await rig.SendAsync(Q);
        Assert.Equal(2, rig.Logs.GetSnapshot().Count(r => r.Id.Id == 2005));
    }

    [Fact]
    public async Task Degraded_fallback_when_cache_lacks_engine_interface()
    {
        using var rig = Rig.Create(opaque: true);

        await rig.SendAsync(Q);
        await rig.SendAsync(Q);

        Assert.Equal([ChatOutcomeKind.WouldMiss, ChatOutcomeKind.WouldHitExact], rig.Observer.Outcomes.Select(o => o.Kind));
        Assert.Equal(2, rig.Inner.Calls);
        Assert.Single(rig.Logs.GetSnapshot(), r => r.Id.Id == 2015);
        Assert.Equal(ChatAdmissionResult.Stored, rig.Observer.Outcomes[0].Admission);
    }

    [Fact]
    public async Task No_unobserved_task_exceptions_after_provider_failure()
    {
        var unobserved = new List<Exception>();
        void Handler(object? sender, UnobservedTaskExceptionEventArgs e) => unobserved.Add(e.Exception);
        TaskScheduler.UnobservedTaskException += Handler;
        try
        {
            using var rig = Rig.Create();
            rig.Embedder.Throw = new InvalidOperationException("embedder");
            rig.Inner.Throw = new InvalidOperationException("provider");
            await Assert.ThrowsAsync<InvalidOperationException>(() => rig.SendAsync(Q));
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Handler;
        }

        Assert.Empty(unobserved);
    }

    [Fact]
    public async Task Store_failure_after_the_caller_cancelled_admission_is_never_an_unobserved_task_exception()
    {
        using var rig = Rig.Create();
        using var block = new SyncBlock();
        using var cts = new CancellationTokenSource();
        string marker = "orphan-" + Guid.NewGuid().ToString("N");
        int thrown = 0;
        rig.Store.OnTryStore = () =>
        {
            block.Hold();
            Interlocked.Exchange(ref thrown, 1);
            throw new InvalidOperationException(marker);
        };

        await AssertNoUnobservedAsync(marker, () => Volatile.Read(ref thrown) != 0, async () =>
        {
            Task<ChatResponse> call = rig.SendAsync(Q, cancellationToken: cts.Token);
            await block.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await cts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
            block.Release(); // the orphaned store call now fails, after nobody waits for it
        });
    }

    [Fact]
    public async Task Scoped_SetAsync_failure_after_the_caller_cancelled_admission_is_never_an_unobserved_task_exception()
    {
        using var rig = Rig.Create();
        using var cts = new CancellationTokenSource();
        string marker = "orphan-" + Guid.NewGuid().ToString("N");
        var set = new TaskCompletionSource<CacheEntry?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hanging = new HangingCache(rig.Cache) { SetResult = set.Task };
        rig.Client.Dispose();
        using var client = new SemdisChatClient(rig.Inner, hanging, new SemdisChatDependenciesBuilder(rig).Create());

        await AssertNoUnobservedAsync(marker, () => set.Task.IsCompleted, async () =>
        {
            Task<ChatResponse> call = client.GetResponseAsync(Rig.Ask(Q), Rig.Opts(), cts.Token);
            await hanging.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await cts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
            set.SetException(new InvalidOperationException(marker));
        });
    }

    // Runs the scenario, waits until the orphan has failed, then lets the finalizer find any task whose fault nobody observed.
    internal static async Task AssertNoUnobservedAsync(string marker, Func<bool> orphanFailed, Func<Task> scenario)
    {
        var unobserved = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        void Handler(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.ToString().Contains(marker, StringComparison.Ordinal))
            {
                unobserved.Enqueue(e.Exception);
            }
        }

        TaskScheduler.UnobservedTaskException += Handler;
        try
        {
            await scenario();
            await WaitUntilAsync(orphanFailed);
            for (int i = 0; i < 20 && unobserved.IsEmpty; i++)
            {
                await Task.Delay(10, TestContext.Current.CancellationToken); // lets the orphan's own completion finish before it is collected
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Assert.Empty(unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Handler;
        }
    }

    // Collects until the object is gone, or gives up: a test then asserts IsAlive.
    internal static async Task CollectUntilGoneAsync(WeakReference reference)
    {
        for (int i = 0; i < 20 && reference.IsAlive; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    internal static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 1000 && !condition(); i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }

    private static (string Stage, string Reason, ChatOutcomeKind Kind) Setup(string row, out Rig rig, Exception boom)
    {
        switch (row)
        {
            case "resolver_throws":
                rig = Rig.Create(beforeBuild: r => r.Resolver.Resolve = (_, _) => throw boom);
                return ("scope", "error", ChatOutcomeKind.Bypassed);
            case "rule_throws":
                rig = Rig.Create(builder: b => b.AddBypassRule(new ThrowingRule(boom)));
                return ("eligibility", "error", ChatOutcomeKind.Bypassed);
            case "policy_throws":
                rig = Rig.Create(deps: d => d.Eligibility = new ThrowingPolicy(boom));
                return ("eligibility", "error", ChatOutcomeKind.Bypassed);
            case "fingerprinter_throws":
                rig = Rig.Create(deps: d => d.Fingerprinter = new ThrowingFingerprinter(boom));
                return ("fingerprint", "error", ChatOutcomeKind.Bypassed);
            case "contributor_throws":
                rig = Rig.Create(builder: b => b.AddFingerprintContributor(new ThrowingContributor(boom)));
                return ("fingerprint", "error", ChatOutcomeKind.Bypassed);
            case "exact_throws":
                rig = Rig.Create(beforeBuild: r => r.Store.OnFindExact = _ => throw boom);
                return ("exact", "error", ChatOutcomeKind.CacheUnavailable);
            case "embedder_throws":
                rig = Rig.Create(beforeBuild: r => r.Embedder.Throw = boom);
                return ("embedding", "error", ChatOutcomeKind.CacheUnavailable);
            case "wrong_dimension":
                rig = Rig.Create(beforeBuild: r => r.Embedder.WrongDimensions = 3);
                return ("embedding", "error", ChatOutcomeKind.CacheUnavailable);
            case "semantic_throws":
                rig = Rig.Create(beforeBuild: r => r.Store.OnFindSimilar = () => throw boom);
                return ("semantic", "error", ChatOutcomeKind.CacheUnavailable);
            case "trystore_throws":
                rig = Rig.Create(beforeBuild: r => r.Store.OnTryStore = () => throw boom);
                return ("admission", "error", ChatOutcomeKind.WouldMiss);
            case "trystore_slow":
                {
                    Rig created = Rig.Create();
                    created.Store.OnTryStore = () => created.Time.Advance(TimeSpan.FromMilliseconds(150)); // the admission deadline is 100 ms
                    rig = created;
                    return ("admission", "timeout", ChatOutcomeKind.WouldMiss);
                }

            case "admission_policy_throws":
                rig = Rig.Create(deps: d => d.Admission = new ThrowingAdmission(boom));
                return ("admission", "error", ChatOutcomeKind.WouldMiss);
            default:
                throw new ArgumentOutOfRangeException(nameof(row), row, null);
        }
    }

    private sealed class ThrowingRule(Exception ex) : IChatBypassRule
    {
        public string Name => "throwing";

        public BypassReason? Evaluate(ChatRequestView request, SemdisChatOptions options) => throw ex;
    }

    private sealed class ThrowingPolicy(Exception ex) : IChatEligibilityPolicy
    {
        public BypassReason? Evaluate(ChatRequestView request, SemdisChatOptions options) => throw ex;
    }

    private sealed class ThrowingFingerprinter(Exception ex) : IChatRequestFingerprinter
    {
        public int Version => 1;

        public bool TryCompute(ChatRequestView request, EmbedderIdentity embedder, out ChatFingerprint fingerprint) => throw ex;
    }

    private sealed class ThrowingContributor(Exception ex) : IFingerprintContributor
    {
        public string Name => "throwing";

        public void Contribute(ChatRequestView request, IFingerprintWriter writer) => throw ex;
    }

    private sealed class ThrowingAdmission(Exception ex) : IChatAdmissionPolicy
    {
        public ChatAdmissionDecision Evaluate(ChatAdmissionCandidate candidate, SemdisChatOptions options) => throw ex;
    }
}
