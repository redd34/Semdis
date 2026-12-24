using System.Threading.Channels;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Semdis.Abstractions.Stores;

namespace Semdis.Tests;

/// <summary>
/// <see cref="SemdisCacheOptions.ShareConcurrentMisses"/>: concurrent identical misses share one factory call. The fake embedder and the
/// in-memory store complete synchronously, so a call that has returned its task has already joined.
/// </summary>
public sealed class SharedMissTests
{
    private const string Question = "how do I return an item";
    private static readonly TimeSpan s_deadline = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ISemdisCache NewCache(IEmbedder? embedder = null, Action<ISemdisCacheBuilder>? configure = null, bool share = true) => SemdisCache.Create("faq", b =>
    {
        b.Configure(o => o.SimilarityThreshold = 0.9999f).UseEmbedder(_ => embedder ?? new CoverageCallbackEmbedder());
        if (share)
        {
            b.Configure(o => o.ShareConcurrentMisses = true);
        }

        configure?.Invoke(b);
    });

    [Fact]
    public async Task By_Default_Every_Concurrent_Miss_Calls_Its_Own_Factory()
    {
        ISemdisScopedCache handle = NewCache(share: false).ForScope(CoverageHelpers.Scope);
        var model = new PendingModel();

        Task<CachedResponse> first = model.Ask(handle, Question, Ct);
        Task<CachedResponse> second = model.Ask(handle, Question, Ct);
        await model.CallsReach(2);
        model.Answer("portal");

        await Task.WhenAll(first, second).WaitAsync(s_deadline, Ct);
        Assert.Equal(2, model.Calls);
    }

    [Fact]
    public async Task Concurrent_Identical_Misses_Share_One_Embedding_And_One_Factory_Call()
    {
        var embedder = new CoverageCallbackEmbedder();
        ISemdisCache cache = NewCache(embedder);
        var model = new PendingModel();

        Task<CachedResponse>[] calls = [.. Enumerable.Range(0, 20).Select(_ => model.Ask(cache.ForScope(CoverageHelpers.Scope), Question, Ct))];
        await model.CallsReach(1);
        model.Answer("portal");
        CachedResponse[] answers = await Task.WhenAll(calls).WaitAsync(s_deadline, Ct);

        Assert.All(answers, answer => Assert.Equal("portal", answer.Text));
        Assert.Equal(1, model.Calls);
        Assert.Equal(1, embedder.Calls);
        Assert.Equal(CacheMatchKind.Exact, (await cache.ForScope(CoverageHelpers.Scope).GetAsync(Question, Ct)).MatchKind);
    }

    [Fact]
    public async Task Different_Handles_For_One_Scope_Share_Their_Misses()
    {
        var embedder = new CoverageCallbackEmbedder();
        ISemdisCache cache = NewCache(embedder);
        for (int i = 0; i < 1024; i++)
        {
            cache.ForScope(CoverageHelpers.Scope with { TenantId = $"tenant {i}" }); // past this many scopes a cache no longer remembers its handles
        }

        ISemdisScopedCache one = cache.ForScope(CoverageHelpers.Scope);
        ISemdisScopedCache other = cache.ForScope(CoverageHelpers.Scope);
        Assert.NotSame(one, other);
        var model = new PendingModel();

        Task<CachedResponse> first = model.Ask(one, Question, Ct);
        Task<CachedResponse> second = model.Ask(other, Question, Ct);
        model.Answer("portal");

        await Task.WhenAll(first, second).WaitAsync(s_deadline, Ct);
        Assert.Equal(1, model.Calls);
        Assert.Equal(1, embedder.Calls); // a call of its own could find the first answer in its semantic lookup, but would embed
    }

    [Theory]
    [InlineData(ExactMatchMode.Normalized, "  how do  I return an item ", 1)]
    [InlineData(ExactMatchMode.Normalized, "How do I return an item", 2)]
    [InlineData(ExactMatchMode.NormalizedIgnoreCase, "How do I return an item", 1)]
    [InlineData(ExactMatchMode.Ordinal, "how do  I return an item", 2)]
    public async Task Questions_Are_Identical_When_The_Exact_Lookup_Says_So(ExactMatchMode mode, string other, int expectedCalls)
    {
        ISemdisScopedCache handle = NewCache(configure: b => b.Configure(o => o.ExactMatch = mode)).ForScope(CoverageHelpers.Scope);
        var model = new PendingModel();

        Task<CachedResponse> first = model.Ask(handle, Question, Ct);
        Task<CachedResponse> second = model.Ask(handle, other, Ct);
        await model.CallsReach(expectedCalls);
        model.Answer("portal");

        await Task.WhenAll(first, second).WaitAsync(s_deadline, Ct);
        Assert.Equal(expectedCalls, model.Calls);
    }

    [Fact]
    public async Task Calls_In_Different_Scopes_Are_Never_Shared()
    {
        ISemdisCache cache = NewCache();
        var contoso = new PendingModel();
        var fabrikam = new PendingModel();

        Task<CachedResponse> first = contoso.Ask(cache.ForScope(CoverageHelpers.Scope), Question, Ct);
        Task<CachedResponse> second = fabrikam.Ask(cache.ForScope(CoverageHelpers.Scope with { TenantId = "fabrikam" }), Question, Ct);
        contoso.Answer("contoso's");
        fabrikam.Answer("fabrikam's");

        Assert.Equal("contoso's", (await first.WaitAsync(s_deadline, Ct)).Text);
        Assert.Equal("fabrikam's", (await second.WaitAsync(s_deadline, Ct)).Text);
    }

    [Theory]
    [InlineData(0)] // the caller whose factory runs
    [InlineData(1)]
    public async Task A_Caller_That_Cancels_Leaves_At_Once_And_Does_Not_Cancel_The_Others(int leaving)
    {
        ISemdisScopedCache handle = NewCache().ForScope(CoverageHelpers.Scope);
        var model = new PendingModel();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        Task<CachedResponse>[] calls = [.. Enumerable.Range(0, 3).Select(i => model.Ask(handle, Question, i == leaving ? cts.Token : Ct))];
        await model.CallsReach(1);
        await cts.CancelAsync();

        OperationCanceledException thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => calls[leaving].WaitAsync(s_deadline, Ct));
        Assert.Equal(cts.Token, thrown.CancellationToken);
        Assert.False(model.Token.IsCancellationRequested);

        model.Answer("portal");
        CachedResponse[] answers = await Task.WhenAll(calls.Where((_, i) => i != leaving)).WaitAsync(s_deadline, Ct);
        Assert.All(answers, answer => Assert.Equal("portal", answer.Text));
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task After_A_Caller_Gives_Up_The_Next_One_Starts_A_New_Call_And_The_Old_One_Ends_With_Its_Last_Caller()
    {
        ISemdisScopedCache handle = NewCache().ForScope(CoverageHelpers.Scope);
        var hung = new PendingModel();
        using var firstDeadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var secondDeadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        Task<CachedResponse> first = hung.Ask(handle, Question, firstDeadline.Token);
        Task<CachedResponse> second = hung.Ask(handle, Question, secondDeadline.Token);
        await hung.CallsReach(1);
        await firstDeadline.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(s_deadline, Ct));

        var next = new PendingModel();
        next.Answer("portal");
        Assert.Equal("portal", (await next.Ask(handle, Question, Ct).WaitAsync(s_deadline, Ct)).Text);
        Assert.False(hung.Token.IsCancellationRequested); // the second caller still waits for it

        await secondDeadline.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(s_deadline, Ct));
        Assert.True(hung.Token.IsCancellationRequested);
        Assert.Equal(1, hung.Calls);
        Assert.Equal(1, next.Calls);
    }

    [Fact]
    public async Task When_Every_Caller_Has_Cancelled_The_Shared_Call_Is_Cancelled_And_The_Next_Caller_Starts_A_New_One()
    {
        ISemdisScopedCache handle = NewCache().ForScope(CoverageHelpers.Scope);
        var abandoned = new PendingModel(ignoresCancellation: true);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        Task<CachedResponse>[] calls = [abandoned.Ask(handle, Question, cts.Token), abandoned.Ask(handle, Question, cts.Token)];
        await abandoned.CallsReach(1);

        await cts.CancelAsync();
        foreach (Task<CachedResponse> call in calls)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(s_deadline, Ct));
        }

        Assert.True(abandoned.Token.IsCancellationRequested);

        // The abandoned factory is still running. A new caller does not wait for it, and its end does not disturb the new call.
        var next = new PendingModel();
        Task<CachedResponse> third = next.Ask(handle, Question, Ct);
        await next.CallsReach(1);
        abandoned.Fail(new InvalidOperationException("too late"));
        Task<CachedResponse> fourth = next.Ask(handle, Question, Ct);
        next.Answer("portal");

        Assert.Equal("portal", (await third.WaitAsync(s_deadline, Ct)).Text);
        Assert.Equal("portal", (await fourth.WaitAsync(s_deadline, Ct)).Text);
        Assert.Equal(1, abandoned.Calls);
        Assert.Equal(1, next.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // such as an HTTP timeout, which no caller asked for
    public async Task A_Failure_Reaches_Every_Caller_And_Is_Not_Remembered(bool cancellation)
    {
        ISemdisScopedCache handle = NewCache().ForScope(CoverageHelpers.Scope);
        Exception failure = cancellation ? new TaskCanceledException("model timed out") : new InvalidOperationException("model down");
        var failing = new PendingModel();

        Task<CachedResponse>[] calls = [.. Enumerable.Range(0, 3).Select(_ => failing.Ask(handle, Question, Ct))];
        failing.Fail(failure);

        foreach (Task<CachedResponse> call in calls)
        {
            Exception thrown = await Assert.ThrowsAnyAsync<Exception>(() => call.WaitAsync(s_deadline, Ct));
            Assert.Equal(failure.Message, thrown.Message);
        }

        var working = new PendingModel();
        working.Answer("portal");
        Assert.Equal("portal", (await working.Ask(handle, Question, Ct).WaitAsync(s_deadline, Ct)).Text);
        Assert.Equal(1, failing.Calls);
    }

    [Fact]
    public async Task A_Finished_Call_Is_Forgotten_Even_When_Its_Answer_Was_Not_Stored()
    {
        ISemdisScopedCache handle = NewCache().ForScope(CoverageHelpers.Scope);
        var stale = new CacheEntryOptions { ExpectedScopeVersion = await handle.GetScopeVersionAsync(Ct) };
        await handle.InvalidateScopeAsync(Ct); // so the answers below are never stored
        var model = new PendingModel();
        model.Answer("portal");

        await model.Ask(handle, Question, Ct, stale).WaitAsync(s_deadline, Ct);
        await model.Ask(handle, Question, Ct, stale).WaitAsync(s_deadline, Ct);

        Assert.Equal(2, model.Calls);
    }

    [Fact]
    public async Task A_Call_After_An_Invalidation_Does_Not_Get_The_Answer_Started_Before_It()
    {
        ISemdisScopedCache handle = NewCache().ForScope(CoverageHelpers.Scope);
        var before = new PendingModel();
        var after = new PendingModel();

        Task<CachedResponse> old = before.Ask(handle, Question, Ct);
        await before.CallsReach(1); // past its semantic lookup, which would find the new answer
        await handle.InvalidateScopeAsync(Ct);
        Task<CachedResponse> fresh = after.Ask(handle, Question, Ct);
        after.Answer("new policy");
        Assert.Equal("new policy", (await fresh.WaitAsync(s_deadline, Ct)).Text);
        before.Answer("old policy");
        Assert.Equal("old policy", (await old.WaitAsync(s_deadline, Ct)).Text);

        Assert.Equal("new policy", (await handle.GetAsync(Question, Ct)).Entry?.Response.Text);
    }

    [Fact]
    public async Task A_Caller_That_Cancels_While_The_Paid_Answer_Is_Being_Stored_Still_Gets_It()
    {
        using var estimator = new BlockingSizeEstimator();
        ISemdisScopedCache handle = NewCache(configure: b => b.UseSizeEstimator(_ => estimator)).ForScope(CoverageHelpers.Scope);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var model = new PendingModel();
        model.Answer("paid for");

        Task<CachedResponse> call = model.Ask(handle, Question, cts.Token);
        await estimator.Entered.WaitAsync(s_deadline, Ct);
        await cts.CancelAsync();
        estimator.Release();

        Assert.Equal("paid for", (await call.WaitAsync(s_deadline, Ct)).Text);
        Assert.True((await handle.GetAsync(Question, Ct)).IsHit);
    }

    [Fact]
    public async Task It_Can_Be_Turned_On_In_Configuration()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Semdis:Defaults:ShareConcurrentMisses"] = "true",
            ["Semdis:Caches:faq:SimilarityThreshold"] = "0.9",
        }).Build();
        using var generator = new FakeEmbeddingGenerator();
        await using ServiceProvider services = CoverageHelpers.Build(s =>
        {
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(generator);
            s.AddSemdis(configuration.GetSection("Semdis")).AddCache("faq");
        });
        ISemdisScopedCache handle = services.GetRequiredService<ISemdisCache>().ForScope(CoverageHelpers.Scope);
        var model = new PendingModel();

        Task<CachedResponse> first = model.Ask(handle, Question, Ct);
        Task<CachedResponse> second = model.Ask(handle, Question, Ct);
        model.Answer("portal");

        await Task.WhenAll(first, second).WaitAsync(s_deadline, Ct);
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task A_Custom_Normalizer_Decides_Which_Questions_Are_Identical()
    {
        ISemdisScopedCache handle = NewCache(configure: b => b.UseNormalizer(_ => new CoverageCountingNormalizer())).ForScope(CoverageHelpers.Scope);
        var model = new PendingModel();

        Task<CachedResponse> first = model.Ask(handle, Question, Ct);
        Task<CachedResponse> second = model.Ask(handle, Question.ToUpperInvariant(), Ct); // this normalizer ignores case
        model.Answer("portal");

        await Task.WhenAll(first, second).WaitAsync(s_deadline, Ct);
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task A_Store_Without_Component_Overrides_Shares_By_The_Default_Normalizer()
    {
        // Such a store always compares questions with the default normalizer, whatever factory is registered.
        await using ServiceProvider services = new ServiceCollection()
            .AddSingleton<IQuestionNormalizerFactory>(new CaseIgnoringNormalizerFactory())
            .AddSemdis()
            .AddCache("faq", c => c
                .Configure(o => { o.SimilarityThreshold = 0.9999f; o.ShareConcurrentMisses = true; })
                .UseEmbedder(_ => new CoverageCallbackEmbedder())
                .UseStore(new LimitedStoreFactory(StoreCapabilities.Baseline)))
            .Services.BuildServiceProvider();
        ISemdisScopedCache handle = services.GetRequiredService<ISemdisCacheProvider>().GetCache("faq").ForScope(CoverageHelpers.Scope);
        var model = new PendingModel();

        Task<CachedResponse> first = model.Ask(handle, Question, Ct);
        Task<CachedResponse> second = model.Ask(handle, Question.ToUpperInvariant(), Ct);
        await model.CallsReach(2);
        model.Answer("portal");

        await Task.WhenAll(first, second).WaitAsync(s_deadline, Ct);
        Assert.Equal(2, model.Calls);
    }

    [Fact]
    public void A_Normalizer_Without_Storage_Keys_Fails_When_The_Cache_Is_Created()
    {
        Assert.Throws<NotSupportedException>(() => NewCache(configure: b => b.UseNormalizer(_ => new KeylessNormalizer())));
        Assert.NotNull(NewCache(configure: b => b.UseNormalizer(_ => new KeylessNormalizer()), share: false));
    }

    /// <summary>A factory that answers only when the test says so, and counts its calls.</summary>
    private sealed class PendingModel(bool ignoresCancellation = false)
    {
        private readonly TaskCompletionSource<CachedResponse> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Channel<bool> _called = Channel.CreateUnbounded<bool>();
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        /// <summary>Gets the token of the last call.</summary>
        public CancellationToken Token { get; private set; }

        public Task<CachedResponse> Ask(ISemdisScopedCache cache, string question, CancellationToken cancellationToken, CacheEntryOptions? options = null) =>
            cache.GetOrCreateAsync(question, this, static (model, token) => model.CallAsync(token), options, cancellationToken).AsTask();

        public async Task CallsReach(int count)
        {
            for (int i = 0; i < count; i++)
            {
                Assert.True(await _called.Reader.ReadAsync(Ct).AsTask().WaitAsync(s_deadline, Ct));
            }
        }

        public void Answer(string text) => _answer.SetResult(new CachedResponse(text));

        public void Fail(Exception exception) => _answer.SetException(exception);

        private async ValueTask<CachedResponse> CallAsync(CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            Interlocked.Increment(ref _calls);
            Assert.True(_called.Writer.TryWrite(true));
            return await (ignoresCancellation ? _answer.Task : _answer.Task.WaitAsync(cancellationToken));
        }
    }

    /// <summary>Holds a write inside the store until the test lets it go.</summary>
    private sealed class BlockingSizeEstimator : ISizeEstimator, IDisposable
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _release = new();

        public Task Entered => _entered.Task;

        public void Release() => _release.Set();

        public void Dispose() => _release.Dispose();

        public long Estimate(string question, string canonicalKey, string response, int dimensions, string[] tags, bool hasExpiry)
        {
            _entered.TrySetResult();
            Assert.True(_release.Wait(s_deadline, Ct));
            return 1;
        }
    }

    /// <summary>Makes every normalizer ignore case, which the default does not.</summary>
    private sealed class CaseIgnoringNormalizerFactory : IQuestionNormalizerFactory
    {
        public IQuestionNormalizer Create(ExactMatchMode mode) => new CoverageCountingNormalizer();
    }

    /// <summary>Compares keys in a way that has no matching storage key.</summary>
    private sealed class KeylessNormalizer : QuestionNormalizerBase
    {
        public override StringComparer KeyComparer => StringComparer.InvariantCulture;

        public override bool IsCanonical(ReadOnlySpan<char> text) => true;

        public override int CanonicalizeInto(ReadOnlySpan<char> text, Span<char> destination)
        {
            text.CopyTo(destination);
            return text.Length;
        }
    }
}
