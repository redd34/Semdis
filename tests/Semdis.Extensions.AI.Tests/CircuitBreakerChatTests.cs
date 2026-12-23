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
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton<ISemdisChatObserver>(observer);
        services.AddSemdis()
            .ConfigureDefaults(o => o.SimilarityThreshold = 0.9f)
            .AddCache("faq", c => c.UseStore(factory).UseEmbedder(_ => embedder = new SpyEmbedder(new VectorEmbedder())))
            .AddCircuitBreaker(o => (o.FailureThreshold, o.BreakDuration) = (Threshold, s_break));
        services.AddSemdisChat("faq", configure: chat => chat.UseSingleTenantScope("public", "kb-1").Configure(o => o.Mode = SemdisChatMode.Serve));
        services.AddChatClient(_ => inner).UseSemdis("faq");
        await using ServiceProvider sp = services.BuildServiceProvider(validateScopes: true);
        IChatClient client = sp.GetRequiredService<IChatClient>();

        // The outage: calls hang until their stage deadline.
        ValueTask Hang(CancellationToken token)
        {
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
