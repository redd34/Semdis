namespace Semdis.Tests.Metrics;

/// <summary>A failing store or embedder is a miss for <c>GetOrCreateAsync</c>: the factory answers, nothing is stored, and the failure is reported.</summary>
[Collection(MetricsGroup.Name)]
public sealed class CacheFailureTests : IDisposable
{
    private const string Name = "failing";
    private const string Question = "how do I return an item";

    private readonly MetricReader _metrics = new();
    private readonly CoverageCallbackEmbedder _embedder = new();
    private readonly List<(string Cache, Exception Error)> _reported = [];
    private int _factoryCalls;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _metrics.Dispose();

    [Theory]
    [InlineData("version", 1)]
    [InlineData("exact", 2)]
    [InlineData("embedding", 2)]
    [InlineData("semantic", 3)]
    [InlineData("write", 4)]
    public async Task The_Factory_Answers_And_The_Cache_Is_Left_Alone_After_A_Failure(string operation, int storeCalls)
    {
        var failure = new TimeoutException("down");
        int calls = 0;
        var store = new StubStore();
        store.Behaviour = () => ++calls == storeCalls && operation != "embedding" ? ValueTask.FromException(failure) : ValueTask.CompletedTask;
        _embedder.OnEmbed = _ => operation == "embedding" ? ValueTask.FromException(failure) : ValueTask.CompletedTask;

        CachedResponse answer = await Ask(NewCache(store), Ct);

        Assert.Equal("paid for", answer.Text);
        Assert.Equal(1, _factoryCalls);
        Assert.Equal(storeCalls, calls);
        Assert.Equal([(Name, failure)], _reported);
        Assert.Equal([$"semdis.cache.fallbacks semdis.operation={operation};error.type=TimeoutException; 1"], _metrics.SeriesOf(Name));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Wrong_Input_Is_Thrown_By_The_Version_Read_And_The_Exact_Lookup(int failingCall)
    {
        int calls = 0;
        var store = new StubStore { Behaviour = () => ++calls == failingCall ? ValueTask.FromException(WrongInput(Question)) : ValueTask.CompletedTask };

        await Assert.ThrowsAsync<ArgumentException>(() => Ask(NewCache(store), Ct));

        Assert.Equal(0, _factoryCalls);
        Assert.Empty(_reported);
    }

    [Fact]
    public async Task A_Caller_That_Cancels_Gets_No_Factory_Call()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _embedder.OnEmbed = async token =>
        {
            await cts.CancelAsync();
            token.ThrowIfCancellationRequested();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Ask(NewCache(new StubStore()), cts.Token));

        Assert.Equal(0, _factoryCalls);
        Assert.Empty(_reported);
    }

    [Fact]
    public async Task ThrowOnCacheFailure_Lets_The_Failure_Reach_The_Caller()
    {
        _embedder.OnEmbed = _ => ValueTask.FromException(new TimeoutException("down"));

        await Assert.ThrowsAsync<TimeoutException>(() => Ask(CreateCache(o => o.ThrowOnCacheFailure = true), Ct));

        Assert.Equal(0, _factoryCalls);
    }

    [Fact]
    public async Task Callers_That_Share_A_Miss_Also_Share_The_Factory_Call_When_The_Embedder_Is_Down()
    {
        var bothJoined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _embedder.OnEmbed = async _ =>
        {
            await bothJoined.Task;
            throw new TimeoutException("down");
        };
        ISemdisCache cache = CreateCache(o => o.ShareConcurrentMisses = true);

        Task<CachedResponse> first = Ask(cache, Ct);
        Task<CachedResponse> second = Ask(cache, Ct);
        bothJoined.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(1, _factoryCalls);
        Assert.Single(_reported);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Null_From_The_Factory_Is_Returned_And_Is_Not_A_Failure(bool keepsSources)
    {
        int calls = 0;
        var store = new StubStore { Behaviour = () => { calls++; return ValueTask.CompletedTask; } };
        var cache = new SemdisCache(Name, store, _embedder) { KeepsSources = keepsSources, OnCacheFailure = Report };

        Assert.Null(await cache.ForScope(CoverageHelpers.Scope).GetOrCreateAsync(Question, static _ => ValueTask.FromResult<CachedResponse>(null!), cancellationToken: Ct));

        Assert.Equal(3, calls); // no write
        Assert.Empty(_reported);
    }

    private static ArgumentException WrongInput(string question) => new($"'{question}' is not a question", nameof(question));

    private SemdisCache NewCache(StubStore store) => new(Name, store, _embedder) { OnCacheFailure = Report };

    private ISemdisCache CreateCache(Action<SemdisCacheOptions> configure) => SemdisCache.Create(Name, b => b
        .Configure(o => { o.SimilarityThreshold = 0.9f; o.OnCacheFailure = Report; })
        .Configure(configure)
        .UseEmbedder(_ => _embedder));

    private Task<CachedResponse> Ask(ISemdisCache cache, CancellationToken cancellationToken) => cache.ForScope(CoverageHelpers.Scope).GetOrCreateAsync(
        Question,
        _ =>
        {
            Interlocked.Increment(ref _factoryCalls);
            return ValueTask.FromResult(new CachedResponse("paid for"));
        },
        cancellationToken: cancellationToken).AsTask();

    // Throws too: a failing handler must not fail the request.
    private void Report(string cache, Exception error)
    {
        _reported.Add((cache, error));
        throw new InvalidOperationException("the handler failed");
    }
}
