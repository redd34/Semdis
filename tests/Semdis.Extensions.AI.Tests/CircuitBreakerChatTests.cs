using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Semdis.Abstractions.Stores;

namespace Semdis.Extensions.AI.Tests;

/// <summary>Issue 31: in an outage only the first requests pay the stage timeout. No request ever fails because of the cache.</summary>
public sealed class CircuitBreakerChatTests
{
    private const int Threshold = 3;
    private static readonly TimeSpan s_break = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData("embedding", true)]
    [InlineData("embedding", false)]
    [InlineData("exact", true)]
    [InlineData("exact", false)]
    public async Task A_dependency_that_hangs_is_left_alone_after_repeated_timeouts_and_used_again_when_it_recovers(string stage, bool honoursToken)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var time = new FakeTimeProvider();
        var inner = new CountingChatClient();
        var observer = new RecordingObserver();
        SpyEmbedder embedder = null!;
        var factory = new SpyStoreFactory();
        int hung = 0;
        using var stopped = new SemaphoreSlim(0);
        await using ServiceProvider sp = Build(time, inner, SemdisChatMode.Serve, factory, e => embedder = e, observer);
        IChatClient client = sp.GetRequiredService<IChatClient>();

        // The outage: calls hang until their stage deadline.
        ValueTask Hang(CancellationToken token)
        {
            token.UnsafeRegister(_ => stopped.Release(), null);
            Interlocked.Increment(ref hung);
            return new ValueTask(Task.Delay(Timeout.Infinite, honoursToken ? token : CancellationToken.None));
        }

        if (stage == "embedding")
        {
            embedder.Before = (_, token) => Hang(token);
        }
        else
        {
            factory.Store.Gate = (_, token) => Hang(token);
        }

        for (int i = 1; i <= Threshold; i++)
        {
            Task<ChatResponse> request = Ask(i);
            while (!request.IsCompleted)
            {
                // The clock moves only once the call hangs. Moved earlier, it can pass the stage deadline before the dependency is reached.
                if (Volatile.Read(ref hung) == i)
                {
                    time.Advance(TimeSpan.FromMilliseconds(10));
                }

                await Task.Delay(1, ct);
            }

            Assert.Equal($"answer {i}", (await request).Text);
            Assert.Equal(i, Volatile.Read(ref hung));

            // The request can end before its hung call is cancelled, which is when the breaker counts it. The breaker registered on the token
            // after Hang did, and the last one registered is called first.
            Assert.True(await stopped.WaitAsync(TimeSpan.FromSeconds(10), ct));
        }

        // Open: the clock stands still, so a request that waited for a timeout would never end.
        ChatResponse open = await Ask(Threshold + 1).WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.Equal($"answer {Threshold + 1}", open.Text);
        Assert.Equal(Threshold, hung);
        ChatCacheOutcome outcome = observer.Outcomes[^1];
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, outcome.Kind);
        Assert.Equal(stage, outcome.FallbackStage);
        Assert.Equal("error", outcome.FallbackReason);

        // Recovered: the next request after the break is a miss that is stored, and the one after it is served.
        embedder.Before = null;
        factory.Store.Gate = null;
        time.Advance(s_break);
        ChatResponse stored = await Ask(100);
        ChatResponse served = await Ask(100);
        Assert.Equal(stored.Text, served.Text);
        Assert.Equal(ChatOutcomeKind.ServedExact, observer.Outcomes[^1].Kind);

        Task<ChatResponse> Ask(int question) =>
            client.GetResponseAsync([new ChatMessage(ChatRole.User, $"question {question}")], new ChatOptions { Temperature = 0f }, ct);
    }

    [Theory]
    [InlineData(false)] // the caller leaves
    [InlineData(true)] // Observe mode stops the probe, because the provider failed first
    public async Task A_lookup_that_is_stopped_before_its_deadline_does_not_open_the_circuit(bool providerFails)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var time = new FakeTimeProvider();
        var inner = new CountingChatClient();
        SpyEmbedder embedder = null!;
        await using ServiceProvider sp = Build(time, inner, SemdisChatMode.Observe, new SpyStoreFactory(), e => embedder = e);
        IChatClient client = sp.GetRequiredService<IChatClient>();
        for (int i = 1; i <= Threshold + 2; i++)
        {
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            embedder.Before = async (_, token) =>
            {
                await using CancellationTokenRegistration registration = token.UnsafeRegister(_ => stopped.TrySetResult(), null);
                reached.SetResult();
                await Task.Delay(Timeout.Infinite, token);
            };
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
            inner.BeforeResponse = async (_, _) =>
            {
                await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), ct); // it fails with CircuitOpenException, so never reached, once the circuit is open
                if (providerFails)
                {
                    throw new HttpRequestException("rate limit");
                }

                await caller.CancelAsync();
                caller.Token.ThrowIfCancellationRequested();
            };

            Exception? error = await Record.ExceptionAsync(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, $"question {i}")], new ChatOptions { Temperature = 0f }, caller.Token));
            Assert.True(providerFails ? error is HttpRequestException : error is OperationCanceledException, error?.ToString());
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        }

        Assert.Equal(Threshold + 2, embedder.Calls);
    }

    [Fact]
    public async Task A_store_that_blocks_past_the_deadline_and_then_answers_opens_the_circuit()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var time = new FakeTimeProvider();
        var factory = new SpyStoreFactory();
        await using ServiceProvider sp = Build(time, new CountingChatClient(), SemdisChatMode.Serve, factory, _ => { });
        IChatClient client = sp.GetRequiredService<IChatClient>();
        int reached = 0;
        factory.Store.Gate = (_, _) =>
        {
            Interlocked.Increment(ref reached);
            time.Advance(TimeSpan.FromMilliseconds(100)); // longer than the exact lookup may take, and no token is cancelled
            return ValueTask.CompletedTask;
        };

        for (int i = 1; i <= Threshold + 2; i++)
        {
            await client.GetResponseAsync([new ChatMessage(ChatRole.User, $"question {i}")], new ChatOptions { Temperature = 0f }, ct);
        }

        // The version read and the exact lookup of one request share a deadline, so each request adds two failures.
        Assert.Equal(Threshold, reached);
    }

    private static ServiceProvider Build(TimeProvider time, CountingChatClient inner, SemdisChatMode mode, SpyStoreFactory factory, Action<SpyEmbedder> created, ISemdisChatObserver? observer = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(time);
        if (observer is not null)
        {
            services.AddSingleton(observer);
        }

        services.AddSemdis()
            .ConfigureDefaults(o => o.SimilarityThreshold = 0.9f)
            .AddCache("faq", c => c.UseStore(factory).UseEmbedder(_ =>
            {
                var embedder = new SpyEmbedder(new VectorEmbedder());
                created(embedder);
                return embedder;
            }))
            .AddCircuitBreaker(o => (o.FailureThreshold, o.BreakDuration) = (Threshold, s_break));
        services.AddSemdisChat("faq", configure: chat => chat.UseSingleTenantScope("public", "kb-1").Configure(o => o.Mode = mode));
        services.AddChatClient(_ => inner).UseSemdis("faq");
        return services.BuildServiceProvider(validateScopes: true);
    }

    private sealed class SpyStoreFactory : SemdisStoreFactoryBase
    {
        private readonly Semdis.Stores.InMemoryStoreFactory _inner = new();

        public SpyStore Store { get; private set; } = null!;

        public override StoreCapabilities Capabilities => _inner.Capabilities;

        protected override ISemdisStore CreateStore(StoreCreationContext context) => Store = new SpyStore(_inner.Create(context));
    }

    private sealed class VectorEmbedder : IEmbedder
    {
        public EmbedderIdentity Identity { get; } = new("fixed", 2);

        public ValueTask<ReadOnlyMemory<float>> EmbedAsync(string text, CancellationToken cancellationToken = default) => new(new[] { 1f, 0f });
    }
}
