using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Semdis.Composition;
using Semdis.InMemory;
using Semdis.Resilience;
using Semdis.Telemetry;
using Semdis.Tests.Metrics;

namespace Semdis.Tests;

/// <summary><c>AddCircuitBreaker()</c>: a store or embedder that keeps failing is not called for a while, then tried again with one call.</summary>
public sealed class CircuitBreakerTests
{
    private static readonly TimeSpan s_break = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_slow = TimeSpan.FromSeconds(1); // the default MinCancelledCallDuration
    private static readonly CacheScope s_scope = StubStore.Entry.Scope;
    private static readonly ReadOnlyMemory<float> s_vector = new[] { 1f, 0f };

    private readonly FakeTimeProvider _time = new();
    private readonly StubStore _inner = new();
    private int _calls;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private CircuitBreakerStore Breaker(int threshold = 3) =>
        new(_inner, "faq", new SemdisCircuitBreakerOptions { FailureThreshold = threshold, BreakDuration = s_break }, _time);

    private void Fail(Func<Exception>? error = null) => _inner.Behaviour = () =>
    {
        Interlocked.Increment(ref _calls);
        throw error?.Invoke() ?? new TimeoutException("down");
    };

    private void Recover() => _inner.Behaviour = () =>
    {
        Interlocked.Increment(ref _calls);
        return ValueTask.CompletedTask;
    };

    private static async Task FailTimes(CircuitBreakerStore store, int times)
    {
        for (int i = 0; i < times; i++)
        {
            await Assert.ThrowsAsync<TimeoutException>(async () => await store.GetScopeVersionAsync(s_scope, Ct));
        }
    }

    private async Task CancelAfter(CircuitBreakerStore store, TimeSpan elapsed)
    {
        using var caller = new CancellationTokenSource();
        _inner.Behaviour = () => new ValueTask(Task.Delay(Timeout.Infinite, caller.Token));
        Task<long> pending = store.GetScopeVersionAsync(s_scope, caller.Token).AsTask();
        _time.Advance(elapsed);
        await caller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
    }

    [Fact]
    public async Task Repeated_Failures_Stop_The_Calls_Until_The_Break_Ends_And_A_Success_Closes()
    {
        CircuitBreakerStore store = Breaker();
        Fail();
        await FailTimes(store, 3);

        CircuitOpenException open = await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.FindExactAsync(s_scope, "q", Ct));
        Assert.Contains("'faq'", open.Message, StringComparison.Ordinal);
        _time.Advance(s_break - TimeSpan.FromTicks(1));
        await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.FindSimilarAsync(s_scope, s_vector, cancellationToken: Ct));
        Assert.Equal(3, _calls);

        Recover();
        _time.Advance(TimeSpan.FromTicks(1));
        Assert.Equal(7, await store.GetScopeVersionAsync(s_scope, Ct));
        Assert.Equal(7, await store.GetScopeVersionAsync(s_scope, Ct));

        Fail(); // closed again, so it takes the full number of failures to open
        await FailTimes(store, 3);
        await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.GetScopeVersionAsync(s_scope, Ct));
    }

    [Fact]
    public async Task A_Failed_Probe_Starts_Another_Break()
    {
        CircuitBreakerStore store = Breaker();
        Fail();
        await FailTimes(store, 3);

        for (int probe = 1; probe <= 3; probe++)
        {
            _time.Advance(s_break);
            await FailTimes(store, 1);
            await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.GetScopeVersionAsync(s_scope, Ct));
            Assert.Equal(3 + probe, _calls);
        }
    }

    [Theory]
    [InlineData(false)] // began before the circuit opened
    [InlineData(true)] // the probe: the next break is counted from its start
    public async Task A_Call_That_Fails_During_A_Break_Does_Not_Make_It_Longer(bool isProbe)
    {
        CircuitBreakerStore store = Breaker();
        var answer = new TaskCompletionSource();
        Task<long> slow;
        if (isProbe)
        {
            Fail();
            await FailTimes(store, 3);
            _time.Advance(s_break);
            slow = StartSlowCall();
        }
        else
        {
            slow = StartSlowCall();
            Fail();
            await FailTimes(store, 3);
        }

        _time.Advance(s_break / 2);
        answer.SetException(new TimeoutException("down"));
        await Assert.ThrowsAsync<TimeoutException>(() => slow);
        Recover();
        await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.GetScopeVersionAsync(s_scope, Ct));

        _time.Advance(s_break / 2);
        Assert.Equal(7, await store.GetScopeVersionAsync(s_scope, Ct));

        Task<long> StartSlowCall()
        {
            _inner.Behaviour = () => new ValueTask(answer.Task);
            return store.GetScopeVersionAsync(s_scope, Ct).AsTask();
        }
    }

    [Fact]
    public async Task A_Success_In_Between_Starts_The_Count_Again()
    {
        CircuitBreakerStore store = Breaker();
        for (int round = 0; round < 3; round++)
        {
            Fail();
            await FailTimes(store, 2);
            Recover();
            await store.GetScopeVersionAsync(s_scope, Ct);
        }

        Assert.Equal(9, _calls);
    }

    [Fact]
    public async Task Only_One_Of_Many_Concurrent_Calls_Probes()
    {
        CircuitBreakerStore store = Breaker();
        Fail();
        await FailTimes(store, 3);
        _time.Advance(s_break);
        _calls = 0;
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _inner.Behaviour = () =>
        {
            Interlocked.Increment(ref _calls);
            return new ValueTask(answer.Task);
        };

        using var start = new Barrier(8);
        Task<long>[] calls = [.. Enumerable.Range(0, 8).Select(_ => Task.Factory.StartNew(
            () =>
            {
                start.SignalAndWait(Ct);
                return store.GetScopeVersionAsync(s_scope, Ct).AsTask();
            },
            Ct,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap())];
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10)); // only a broken breaker gets here
        while (calls.Count(c => c.IsFaulted) < 7)
        {
            await Task.Delay(1, deadline.Token);
        }

        Assert.Equal(1, _calls);
        answer.SetResult();
        Assert.Equal(7, await Assert.Single(calls, c => !c.IsFaulted));
        Assert.All(calls.Where(c => c.IsFaulted), c => Assert.IsType<CircuitOpenException>(c.Exception!.InnerException));
        Assert.Equal(7, await store.GetScopeVersionAsync(s_scope, Ct));
    }

    [Fact]
    public async Task A_Probe_That_Never_Returns_Does_Not_Block_The_Next_One()
    {
        CircuitBreakerStore store = Breaker();
        Fail();
        await FailTimes(store, 3);
        _inner.Behaviour = () => new ValueTask(new TaskCompletionSource().Task);
        _time.Advance(s_break);
        Task<long> stuck = store.GetScopeVersionAsync(s_scope, Ct).AsTask();
        await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.GetScopeVersionAsync(s_scope, Ct));

        Recover();
        _time.Advance(s_break);

        Assert.Equal(7, await store.GetScopeVersionAsync(s_scope, Ct));
        Assert.False(stuck.IsCompleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Call_Cancelled_By_Its_Deadline_Counts_Once_Even_If_It_Ignores_The_Token(bool answersLate)
    {
        CircuitBreakerStore store = Breaker();
        for (int i = 0; i < 3; i++)
        {
            var answer = new TaskCompletionSource();
            _inner.Behaviour = () =>
            {
                _calls++;
                return new ValueTask(answer.Task);
            };
            using var deadline = new CancellationTokenSource();
            Task<long> pending = store.GetScopeVersionAsync(s_scope, deadline.Token).AsTask();
            _time.Advance(s_slow);
            await deadline.CancelAsync();
            if (answersLate)
            {
                answer.SetResult();
                Assert.Equal(7, await pending); // too late to count as an answer
            }
            else if (i < 2)
            {
                answer.SetCanceled(deadline.Token);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
            }

            Assert.Equal(i + 1, _calls);
        }

        await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.GetScopeVersionAsync(s_scope, Ct));
    }

    [Fact]
    public async Task A_Caller_That_Gives_Up_Early_Does_Not_Count()
    {
        CircuitBreakerStore store = Breaker();
        for (int i = 0; i < 6; i++)
        {
            await CancelAfter(store, s_slow - TimeSpan.FromTicks(1));
        }

        Recover();
        Assert.Equal(7, await store.GetScopeVersionAsync(s_scope, Ct));
    }

    [Theory]
    [InlineData(false, false)] // the caller left before its deadline
    [InlineData(true, true)]
    public async Task With_A_Known_Deadline_Only_A_Passed_One_Counts_However_Short(bool passed, bool opens)
    {
        CircuitBreakerStore store = Breaker();
        for (int i = 0; i < 3; i++)
        {
            await CallUnderDeadline();
        }

        Recover();
        Exception? error = await Record.ExceptionAsync(async () => await store.GetScopeVersionAsync(s_scope, Ct));
        Assert.Equal(opens, error is CircuitOpenException);

        async Task CallUnderDeadline()
        {
            var deadline = new CallDeadline(_time, TimeSpan.FromMilliseconds(25));
            CallDeadline.Current = deadline;
            if (passed)
            {
                deadline.MarkPassed(); // the caller's timer was a little early
            }

            await CancelAfter(store, TimeSpan.FromMilliseconds(24));
        }
    }

    [Fact]
    public async Task With_A_Zero_Minimum_Every_Cancelled_Call_Counts()
    {
        var store = new CircuitBreakerStore(_inner, "faq", new SemdisCircuitBreakerOptions { FailureThreshold = 1, MinCancelledCallDuration = TimeSpan.Zero }, _time);
        await CancelAfter(store, TimeSpan.Zero);

        await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.GetScopeVersionAsync(s_scope, Ct));
    }

    [Fact]
    public async Task A_Call_That_Blocks_Past_Its_Deadline_Counts_Although_It_Answers()
    {
        CircuitBreakerStore store = Breaker();
        for (int i = 0; i < 3; i++)
        {
            using var deadline = new CancellationTokenSource(s_slow, _time);
            _inner.Behaviour = () =>
            {
                _time.Advance(s_slow); // the timer fires while the call holds its thread
                return ValueTask.CompletedTask;
            };
            Assert.Equal(7, await store.GetScopeVersionAsync(s_scope, deadline.Token));
        }

        await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.GetScopeVersionAsync(s_scope, Ct));
    }

    [Fact]
    public async Task An_Already_Cancelled_Call_Neither_Counts_Nor_Uses_Up_The_Probe()
    {
        CircuitBreakerStore store = Breaker(threshold: 1);
        var cancelled = new CancellationToken(canceled: true);
        Recover();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.GetScopeVersionAsync(s_scope, cancelled));
        Assert.Equal(7, await store.GetScopeVersionAsync(s_scope, Ct));

        Fail();
        await FailTimes(store, 1);
        Recover();
        _time.Advance(s_break);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.GetScopeVersionAsync(s_scope, cancelled));
        Assert.Equal(7, await store.GetScopeVersionAsync(s_scope, Ct));
    }

    [Fact]
    public async Task A_Call_The_Caller_Got_Wrong_Does_Not_Count()
    {
        CircuitBreakerStore store = Breaker(threshold: 1);
        Fail(static () => Assert.Throws<ArgumentException>(static () => EmbeddingValidator.GetValidatedNorm([0f, 0f], 2, "embedding"))); // what a store throws for a bad vector
        await Assert.ThrowsAsync<ArgumentException>(async () => await store.FindSimilarAsync(s_scope, s_vector, cancellationToken: Ct));
        Fail(() => new CacheEntryTooLargeException(2, 1));
        await Assert.ThrowsAsync<CacheEntryTooLargeException>(async () => await store.StoreAsync(s_scope, "q", new CachedResponse("a"), s_vector, cancellationToken: Ct));
        Fail(() => new CacheEntryRefusedException());
        await Assert.ThrowsAsync<CacheEntryRefusedException>(async () => await store.StoreAsync(s_scope, "q", new CachedResponse("a"), s_vector, cancellationToken: Ct));

        Recover();
        Assert.Equal(7, await store.GetScopeVersionAsync(s_scope, Ct));
    }

    [Theory]
    [InlineData(nameof(StoreStatus.RejectedTooLarge))]
    [InlineData(nameof(StoreStatus.RejectedByPolicy))]
    public async Task A_Refused_Write_Is_Not_An_Answer_Of_The_Store(string status)
    {
        CircuitBreakerStore store = Breaker(threshold: 2);
        Fail();
        await FailTimes(store, 1);
        Recover();
        _inner.WriteResult = status == nameof(StoreStatus.RejectedByPolicy) ? StoreResult.RejectedByPolicy("untrusted") : StoreResult.RejectedTooLarge(10);
        await store.TryStoreAsync(s_scope, "q", new CachedResponse("a"), s_vector, cancellationToken: Ct); // refused before the database is asked

        Fail();
        await FailTimes(store, 1);

        await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.GetScopeVersionAsync(s_scope, Ct));
    }

    [Fact]
    public async Task A_Write_Refused_After_Its_Deadline_Is_Not_A_Failure_Of_The_Store()
    {
        CircuitBreakerStore store = Breaker(threshold: 1);
        using var deadline = new CancellationTokenSource(s_slow, _time);
        _inner.WriteResult = StoreResult.RejectedByPolicy("untrusted");
        _inner.Behaviour = () =>
        {
            _time.Advance(s_slow); // a slow policy
            return ValueTask.CompletedTask;
        };
        await store.TryStoreAsync(s_scope, "q", new CachedResponse("a"), s_vector, cancellationToken: deadline.Token);

        Recover();
        Assert.Equal(7, await store.GetScopeVersionAsync(s_scope, Ct));
    }

    [Fact]
    public async Task Lookups_And_Writes_Stop_But_Removals_And_Maintenance_Always_Reach_The_Store()
    {
        CircuitBreakerStore store = Breaker(threshold: 1);
        Fail();
        await FailTimes(store, 1);
        Recover();
        _calls = 0;

        await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.GetScopeVersionAsync(s_scope, Ct));
        await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.FindExactAsync(s_scope, "q", Ct));
        await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.FindSimilarAsync(s_scope, s_vector, cancellationToken: Ct));
        await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.StoreAsync(s_scope, "q", new CachedResponse("a"), s_vector, cancellationToken: Ct));
        await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.TryStoreAsync(s_scope, "q", new CachedResponse("a"), s_vector, cancellationToken: Ct));
        Assert.Equal(0, _calls);

        await store.RemoveAsync(s_scope, Guid.NewGuid(), Ct);
        await store.RemoveScopeAsync(s_scope, Ct);
        await store.RemoveTenantAsync("contoso", Ct);
        await store.RemoveByTagAsync(s_scope, "tag", Ct);
        await store.CompactAsync(Ct);
        await store.GetStatsAsync(Ct);
        Assert.Equal(6, _calls);
        Assert.Equal(_inner.SimilarityThreshold, store.SimilarityThreshold);
        await Assert.ThrowsAsync<CircuitOpenException>(async () => await store.GetScopeVersionAsync(s_scope, Ct));
    }

    [Fact]
    public async Task With_The_Embedder_Down_Exact_Hits_Go_On_And_The_Embedder_Is_Left_Alone()
    {
        var embedder = new CoverageCallbackEmbedder();
        await using ServiceProvider services = Build(b => b
            .AddCache("faq", c => c.UseEmbedder(_ => embedder))
            .AddCache("other", c => c.UseEmbedder(_ => embedder))
            .AddCircuitBreaker(o => o.FailureThreshold = 2)
            .AddCircuitBreaker(o => o.BreakDuration = s_break));
        ISemdisScopedCache cache = services.GetRequiredKeyedService<ISemdisCache>("faq").ForScope(CoverageHelpers.Scope);
        await cache.SetAsync("known", new CachedResponse("1"), cancellationToken: Ct);
        embedder.OnEmbed = _ => throw new HttpRequestException("down");

        await Assert.ThrowsAsync<HttpRequestException>(async () => await cache.GetAsync("new", Ct));
        await Assert.ThrowsAsync<HttpRequestException>(async () => await cache.GetAsync("new", Ct));
        int calls = embedder.Calls;
        await Assert.ThrowsAsync<CircuitOpenException>(async () => await cache.GetAsync("new", Ct));
        Assert.Equal(calls, embedder.Calls);
        Assert.True((await cache.GetAsync("known", Ct)).IsHit);

        // Each cache finds out for itself.
        await Assert.ThrowsAsync<HttpRequestException>(async () => await services.GetRequiredKeyedService<ISemdisCache>("other").ForScope(CoverageHelpers.Scope).GetAsync("new", Ct));

        embedder.OnEmbed = null;
        _time.Advance(s_break);
        Assert.False((await cache.GetAsync("new", Ct)).IsHit);
    }

    [Fact]
    public async Task Without_AddCircuitBreaker_Nothing_Is_Wrapped()
    {
        await using ServiceProvider services = Build(b => b.AddCache("faq"));
        var cache = (SemdisCache)services.GetRequiredKeyedService<ISemdisCache>("faq");

        Assert.IsType<InMemoryStore>(cache.Store);
        Assert.IsNotType<CircuitBreakerEmbedder>(cache.Embedder);
    }

    [Fact]
    public async Task It_Wraps_Once_And_Its_Place_Among_The_Decorators_Follows_The_Registration()
    {
        await using ServiceProvider services = Build(b => b.AddCircuitBreaker().AddMetrics().AddCache("faq").AddCircuitBreaker());
        var cache = (SemdisCache)services.GetRequiredKeyedService<ISemdisCache>("faq");

        CircuitBreakerStore store = Assert.IsType<CircuitBreakerStore>(Assert.IsType<MeteredStore>(cache.Store).Inner);
        Assert.IsType<InMemoryStore>(store.Inner);
        CircuitBreakerEmbedder embedder = Assert.IsType<CircuitBreakerEmbedder>(cache.Embedder);
        Assert.IsNotType<CircuitBreakerEmbedder>(embedder.Inner);
        Assert.Equal(embedder.Inner.Identity, embedder.Identity);
    }

    [Fact]
    public void An_Embedder_Decorator_That_Returns_Nothing_Fails_With_Its_Name()
    {
        using ServiceProvider services = Build(b => b.AddCache("faq").Services.AddSingleton<IEmbedderDecorator>(new NullDecorator()));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => services.GetRequiredKeyedService<ISemdisCache>("faq"));
        Assert.Contains("'faq'", error.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(NullDecorator), error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 30, 1)]
    [InlineData(5, 0.5, 1)]
    [InlineData(5, 90_000, 1)]
    [InlineData(5, 30, -1)]
    [InlineData(5, 30, 90_000)]
    public async Task Settings_Out_Of_Range_Fail_At_Startup(int threshold, double breakSeconds, double minCancelledSeconds)
    {
        await using ServiceProvider services = Build(b => b.AddCache("faq").AddCircuitBreaker(o =>
        {
            o.FailureThreshold = threshold;
            o.BreakDuration = TimeSpan.FromSeconds(breakSeconds);
            o.MinCancelledCallDuration = TimeSpan.FromSeconds(minCancelledSeconds);
        }));

        await Assert.ThrowsAnyAsync<Exception>(() => services.ValidateOnStartAsync(Ct));
        Assert.Throws<OptionsValidationException>(() => services.GetRequiredKeyedService<ISemdisCache>("faq"));
    }

    [Fact]
    public void Settings_That_Cannot_Work_Are_Refused_Without_A_Container_Too()
    {
        Assert.Throws<ArgumentException>(() => new CircuitBreakerStore(_inner, "faq", new SemdisCircuitBreakerOptions { FailureThreshold = 0 }));
        Assert.Throws<ArgumentException>(() => new CircuitBreakerEmbedder(new CoverageCallbackEmbedder(), "faq", new SemdisCircuitBreakerOptions { BreakDuration = TimeSpan.Zero }));
        Assert.Throws<ArgumentException>(() => new CircuitBreakerStore(_inner, "faq", new SemdisCircuitBreakerOptions { MinCancelledCallDuration = TimeSpan.FromTicks(-1) }));
    }

    [Fact]
    public async Task A_Healthy_Store_Costs_No_Allocation()
    {
#if DEBUG
        Assert.Skip("A Debug build allocates for every async method. CI runs Release.");
#endif
        CircuitBreakerStore store = Breaker();
        for (int i = 0; i < 100; i++)
        {
            await Lookups();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        await Lookups();

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

        async ValueTask Lookups()
        {
            await store.GetScopeVersionAsync(s_scope, Ct);
            await store.FindExactAsync(s_scope, "q", Ct);
            await store.FindSimilarAsync(s_scope, s_vector, cancellationToken: Ct);
        }
    }

    private ServiceProvider Build(Action<ISemdisBuilder> configure) => CoverageHelpers.Build(services =>
    {
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
        configure(services.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.99f));
    });

    private sealed class NullDecorator : IEmbedderDecorator
    {
        public IEmbedder Decorate(ComponentContext context, IEmbedder embedder) => null!;
    }
}
