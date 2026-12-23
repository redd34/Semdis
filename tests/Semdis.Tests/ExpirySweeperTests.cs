using System.Threading.Channels;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Semdis.Abstractions.Stores;
using Semdis.Sweeping;
using Semdis.Tests.Metrics;

namespace Semdis.Tests;

/// <summary><c>AddSweeper()</c>: expired entries go on a timer, one cache cannot disturb another, and the container stops it.</summary>
public sealed class ExpirySweeperTests : IDisposable
{
    private static readonly TimeSpan s_interval = TimeSpan.FromMinutes(1);

    private readonly FakeTimeProvider _time = new();
    private readonly CancellationTokenSource _deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

    public ExpirySweeperTests() => _deadline.CancelAfter(TimeSpan.FromSeconds(30)); // only a broken sweeper gets here: nothing waits for real time

    private CancellationToken Ct => _deadline.Token;

    public void Dispose() => _deadline.Dispose();

    private ServiceProvider Build(Action<ISemdisBuilder> configure) => CoverageHelpers.Build(services =>
    {
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
        configure(services.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.99f));
    });

    [Fact]
    public async Task Expired_Entries_Are_Removed_After_The_Interval()
    {
        await using ServiceProvider services = Build(b => b.AddCache("faq").AddSweeper(o => o.Interval = s_interval));
        var cache = (SemdisCache)services.GetRequiredKeyedService<ISemdisCache>("faq");
        ISemdisScopedCache scoped = cache.ForScope(CoverageHelpers.Scope);
        await scoped.SetAsync("short", new CachedResponse("1"), new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(1) }, Ct);
        await scoped.SetAsync("two words long", new CachedResponse("2"), cancellationToken: Ct);

        _time.Advance(s_interval - TimeSpan.FromTicks(1));
        Assert.Equal(2, (await cache.Store.GetStatsAsync(Ct)).EntryCount);

        _time.Advance(TimeSpan.FromTicks(1));
        while ((await cache.Store.GetStatsAsync(Ct)).EntryCount == 2)
        {
            await Task.Yield(); // the sweep runs on the thread pool
        }

        Assert.True((await scoped.GetAsync("two words long", Ct)).IsHit);
    }

    [Fact]
    public async Task Without_AddSweeper_Nothing_Is_Compacted()
    {
        var store = new SignallingStore();
        await using ServiceProvider services = Build(b => b.AddCache("faq", c => c.UseStore(store)));
        _ = services.GetRequiredKeyedService<ISemdisCache>("faq");

        Assert.Null(services.GetService<IExpirySweeper>());
        _time.Advance(TimeSpan.FromDays(1));
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task The_Startup_Check_Starts_Every_Cache_And_A_Second_AddSweeper_Adds_No_Second_Timer()
    {
        var one = new SignallingStore();
        var two = new SignallingStore();
        await using ServiceProvider services = Build(b => b
            .AddSweeper(o => o.Interval = TimeSpan.FromHours(1))
            .AddCache("one", c => c.UseStore(one))
            .AddCache("two", c => c.UseStore(two))
            .AddSweeper(o => o.Interval = s_interval));
        await services.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(Ct);

        for (int sweep = 1; sweep <= 3; sweep++)
        {
            _time.Advance(s_interval);
            await one.CompactedAsync(Ct);
            await two.CompactedAsync(Ct);
            Assert.Equal((sweep, sweep), (one.Calls, two.Calls));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Failing_Cache_Is_Reported_And_Tried_Again_And_The_Others_Go_On(bool handlerThrows)
    {
        var broken = new SignallingStore { OnCompact = _ => throw new InvalidOperationException("database down") };
        var stuck = new SignallingStore { OnCompact = token => new ValueTask(Task.Delay(Timeout.Infinite, token)) };
        var healthy = new SignallingStore();
        var errors = Channel.CreateUnbounded<string>();
        await using ServiceProvider services = Build(b => b
            .AddCache("broken", c => c.UseStore(broken))
            .AddCache("stuck", c => c.UseStore(stuck))
            .AddCache("healthy", c => c.UseStore(healthy))
            .AddSweeper(o =>
            {
                o.Interval = s_interval;
                o.OnError = (name, error) =>
                {
                    errors.Writer.TryWrite($"{name}: {error.Message}");
                    if (handlerThrows)
                    {
                        throw new InvalidOperationException("handler");
                    }
                };
            }));
        await services.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(Ct);

        for (int i = 0; i < 3; i++)
        {
            _time.Advance(s_interval);
            Assert.Equal("broken: database down", await errors.Reader.ReadAsync(Ct));
            await healthy.CompactedAsync(Ct);
        }

        await stuck.CompactedAsync(Ct);
        Assert.Equal(1, stuck.Calls); // a slow sweep never overlaps itself
        await services.DisposeAsync();
        Assert.Equal(3, broken.Calls);
        Assert.False(errors.Reader.TryRead(out _)); // stopping the stuck sweep is not an error
    }

    [Fact]
    public async Task Disposing_The_Container_Cancels_A_Running_Sweep_And_Waits_For_It_Without_An_Error()
    {
        bool ended = false;
        int errors = 0;
        var store = new SignallingStore
        {
            OnCompact = async token =>
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                finally
                {
                    await Task.Yield();
                    ended = true;
                }
            },
        };
        ServiceProvider services = Build(b => b.AddCache("faq", c => c.UseStore(store)).AddSweeper(o =>
        {
            o.Interval = s_interval;
            o.OnError = (_, _) => errors++;
        }));
        _ = services.GetRequiredKeyedService<ISemdisCache>("faq");
        _time.Advance(s_interval);
        await store.CompactedAsync(Ct);

        await services.DisposeAsync();

        Assert.True(ended);
        Assert.Equal(0, errors);
        _time.Advance(s_interval);
        Assert.Equal(1, store.Calls);
    }

    [Fact]
    public async Task The_Sweeper_Stops_Before_Anything_The_Store_Was_Built_From_Is_Disposed()
    {
        bool sweepEndedFirst = false;
        bool ended = false;
        var store = new SignallingStore
        {
            OnCompact = async token =>
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                finally
                {
                    ended = true;
                }
            },
        };
        ServiceProvider services = Build(b =>
        {
            b.Services.AddSingleton(_ => new Connection(() => sweepEndedFirst = ended));
            b.AddSweeper(o => o.Interval = s_interval).AddCache("faq", c => c.UseStore(context =>
            {
                _ = context.Services!.GetRequiredService<Connection>();
                return store;
            }));
        });
        _ = services.GetRequiredKeyedService<ISemdisCache>("faq");
        _time.Advance(s_interval);
        await store.CompactedAsync(Ct);

        await services.DisposeAsync();

        Assert.True(sweepEndedFirst);
    }

    [Fact]
    public async Task Disposing_Synchronously_Also_Stops_The_Sweeping()
    {
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new SignallingStore
        {
            OnCompact = async token =>
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                finally
                {
                    cancelled.SetResult();
                }
            },
        };
        ServiceProvider services = Build(b => b.AddCache("faq", c => c.UseStore(store)).AddSweeper(o => o.Interval = s_interval));
        _ = services.GetRequiredKeyedService<ISemdisCache>("faq");
        _time.Advance(s_interval);
        await store.CompactedAsync(Ct);

#pragma warning disable VSTHRD103, S6966 // The synchronous path is what this test is about.
        services.Dispose();
#pragma warning restore VSTHRD103, S6966

        await cancelled.Task.WaitAsync(Ct); // the timer waits on the same token as the sweep
        _time.Advance(s_interval);
        Assert.Equal(1, store.Calls);
    }

    [Fact]
    public async Task The_Sweep_Does_Not_Run_In_The_Context_Of_The_Request_That_Created_The_Cache()
    {
        var request = new AsyncLocal<string?> { Value = "request" };
        string? seen = "not run";
        var store = new SignallingStore
        {
            OnCompact = _ =>
            {
                seen = request.Value;
                return ValueTask.CompletedTask;
            },
        };
        await using ServiceProvider services = Build(b => b.AddCache("faq", c => c.UseStore(store)).AddSweeper(o => o.Interval = s_interval));
        _ = services.GetRequiredKeyedService<ISemdisCache>("faq");

        _time.Advance(s_interval);
        await store.CompactedAsync(Ct);

        Assert.Null(seen);
        Assert.Equal("request", request.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(0.5)]
    [InlineData(60 * 60 * 24 * 50)]
    public async Task An_Interval_No_Timer_Can_Use_Fails_At_Startup(double seconds)
    {
        await using ServiceProvider services = Build(b => b.AddCache("faq").AddSweeper(o => o.Interval = TimeSpan.FromSeconds(seconds)));

        Exception error = await Assert.ThrowsAnyAsync<Exception>(async () => await services.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(Ct));

        Assert.Contains(nameof(SemdisSweeperOptions.Interval), error.ToString(), StringComparison.Ordinal);
        Assert.Throws<OptionsValidationException>(() => services.GetRequiredKeyedService<ISemdisCache>("faq"));
    }

    [Fact]
    public async Task A_Sweeper_Takes_One_Cache()
    {
        await using ServiceProvider services = Build(b => b.AddCache("faq").AddSweeper());
        ISemdisCache cache = services.GetRequiredKeyedService<ISemdisCache>("faq");
        await using var sweeper = new ExpirySweeper(Options.Create(new SemdisSweeperOptions()), _time);

        Assert.Throws<ArgumentNullException>(() => sweeper.Start(null!));
        sweeper.Start(cache);

        Assert.Throws<InvalidOperationException>(() => sweeper.Start(cache));
    }

    private sealed class Connection(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    /// <summary>A store, and the factory that returns it, whose <c>CompactAsync</c> tells the test that it was called.</summary>
    private sealed class SignallingStore : SemdisStoreFactoryBase, ISemdisStore
    {
        private readonly StubStore _inner = new();
        private readonly Channel<bool> _called = Channel.CreateUnbounded<bool>();
        private int _calls;

        public Func<CancellationToken, ValueTask> OnCompact { get; init; } = static _ => ValueTask.CompletedTask;

        public int Calls => Volatile.Read(ref _calls);

        public override StoreCapabilities Capabilities => StoreCapabilities.Baseline;

        public float SimilarityThreshold => _inner.SimilarityThreshold;

        public Task<bool> CompactedAsync(CancellationToken cancellationToken) => _called.Reader.ReadAsync(cancellationToken).AsTask();

        public async ValueTask<int> CompactAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            try
            {
                ValueTask pending = OnCompact(cancellationToken);
                _called.Writer.TryWrite(true);
                await pending;
            }
            catch (InvalidOperationException)
            {
                _called.Writer.TryWrite(true);
                throw;
            }

            return 0;
        }

        public ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default) => _inner.GetStatsAsync(cancellationToken);

        public ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default) => _inner.StoreAsync(scope, question, response, embedding, options, cancellationToken);

        public ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default) => _inner.TryStoreAsync(scope, question, response, embedding, options, cancellationToken);

        public ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default) => _inner.FindExactAsync(scope, question, cancellationToken);

        public ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default) => _inner.FindSimilarAsync(scope, embedding, threshold, cancellationToken);

        public ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default) => _inner.GetScopeVersionAsync(scope, cancellationToken);

        public ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default) => _inner.RemoveAsync(scope, entryId, cancellationToken);

        public ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default) => _inner.RemoveScopeAsync(scope, cancellationToken);

        public ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default) => _inner.RemoveByTagAsync(scope, tag, cancellationToken);

        protected override ISemdisStore CreateStore(StoreCreationContext context) => this;
    }
}
