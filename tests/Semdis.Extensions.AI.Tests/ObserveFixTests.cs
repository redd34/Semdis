using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

public sealed class ObserveFixTests
{
    private const string Q = "what is the capital of france";

    [Fact]
    public async Task Resolver_receives_an_immutable_snapshot_not_the_callers_objects()
    {
        using var rig = Rig.Create();
        ChatRequestView? seen = null;
        rig.Resolver.Resolve = (view, _) =>
        {
            seen = view;
            return new ValueTask<ChatScopeResolution>(ChatScopeResolution.Resolved("tenant-A", "auth-1", "rev-1"));
        };
        IList<ChatMessage> messages = Rig.Ask(Q);
        ChatOptions options = Rig.Opts();

        await rig.Client.GetResponseAsync(messages, options, TestContext.Current.CancellationToken);
        Assert.NotNull(seen);
        Assert.NotSame(options, seen.Options);
        Assert.NotSame(messages, seen.Messages);
        Assert.NotSame(messages[0], seen.Messages[0]);

        // Mutating or reusing the caller's objects afterwards never reaches the resolver's view.
        options.ModelId = "other";
        options.AdditionalProperties = new AdditionalPropertiesDictionary { ["x"] = 1 };
        messages[0].Contents.Clear();
        messages.Add(new ChatMessage(ChatRole.User, "more"));
        Assert.NotEqual("other", seen.Options!.ModelId);
        Assert.Null(seen.Options.AdditionalProperties);
        Assert.Single(seen.Messages);
        Assert.Equal(Q, seen.Question);
    }

    [Fact]
    public async Task Concurrent_provider_starts_before_a_synchronously_blocking_resolver_finishes()
    {
        using var rig = Rig.Create();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        rig.Resolver.Resolve = (_, _) =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10), CancellationToken.None);
            return new ValueTask<ChatScopeResolution>(ChatScopeResolution.Resolved("tenant-A", "auth-1", "rev-1"));
        };

        Task<ChatResponse> call = Task.Run(() => rig.SendAsync(Q), TestContext.Current.CancellationToken);
        try
        {
            await WaitUntilAsync(() => rig.Inner.Calls == 1);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken) || rig.Inner.Calls == 1);
            Assert.False(release.IsSet);
        }
        finally
        {
            release.Set();
        }

        await call;
    }

    [Fact]
    public async Task Concurrent_provider_starts_before_a_synchronously_blocking_embedder_finishes()
    {
        using var rig = Rig.Create();
        using var release = new ManualResetEventSlim();
        rig.Embedder.Before = (_, _) =>
        {
            release.Wait(TimeSpan.FromSeconds(10), CancellationToken.None);
            return ValueTask.CompletedTask;
        };

        Task<ChatResponse> call = Task.Run(() => rig.SendAsync(Q), TestContext.Current.CancellationToken);
        try
        {
            await WaitUntilAsync(() => rig.Inner.Calls == 1);
            Assert.False(release.IsSet);
        }
        finally
        {
            release.Set();
        }

        await call;
    }

    [Fact]
    public async Task Provider_response_is_returned_when_scoped_SetAsync_never_completes()
    {
        using var rig = Rig.Create();
        var hanging = new HangingCache(rig.Cache);
        rig.Client.Dispose();
        using var client = new SemdisChatClient(rig.Inner, hanging, new SemdisChatDependenciesBuilder(rig).Create());

        Task<ChatResponse> call = client.GetResponseAsync(Rig.Ask(Q), Rig.Opts(), TestContext.Current.CancellationToken);
        await hanging.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Stopwatch watch = Stopwatch.StartNew();
        while (!call.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            rig.Time.Advance(TimeSpan.FromSeconds(10));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(call.IsCompleted, "response withheld past the Admission deadline");
        ChatResponse response = await call;
        Assert.Equal("answer 1", response.Text);
        Assert.Equal(ChatAdmissionResult.TimedOut, Assert.Single(rig.Observer.Outcomes).Admission);
    }

    [Fact]
    public async Task Provider_response_is_returned_while_a_scoped_SetAsync_blocks_its_thread_synchronously()
    {
        using var rig = Rig.Create();
        using var block = new SyncBlock();
        var hanging = new HangingCache(rig.Cache) { BeforeSet = block.Hold };
        rig.Client.Dispose();
        using var client = new SemdisChatClient(rig.Inner, hanging, new SemdisChatDependenciesBuilder(rig).Create());

        Task<ChatResponse> call = client.GetResponseAsync(Rig.Ask(Q), Rig.Opts(), TestContext.Current.CancellationToken);
        await hanging.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        rig.Time.Advance(TimeSpan.FromMilliseconds(101));
        ChatResponse response = await call.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.False(block.Returned, "the response waited for a store call that blocked its thread");
        Assert.Equal("answer 1", response.Text);
        Assert.Equal(ChatAdmissionResult.TimedOut, Assert.Single(rig.Observer.Outcomes).Admission);
    }

    [Fact]
    public async Task Stream_outcome_is_emitted_even_when_the_inner_enumerator_dispose_throws()
    {
        using var rig = Rig.Create();
        rig.Inner.FixedStream = new ThrowingDisposeStream();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using IAsyncEnumerator<ChatResponseUpdate> enumerator = rig.Client.GetStreamingResponseAsync(Rig.Ask(Q), Rig.Opts(), TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
            Assert.True(await enumerator.MoveNextAsync(), "stream produced no update before the enumerator was disposed");
            Assert.NotNull(enumerator.Current);
        });

        ChatCacheOutcome outcome = Assert.Single(rig.Observer.Outcomes);
        Assert.Equal(ChatProviderResult.Abandoned, outcome.ProviderResult);
    }

    [Fact]
    public async Task Failure_detail_is_not_logged_by_CaptureText_alone()
    {
        using var rig = Rig.Create(o => o.CaptureText = true);
        rig.Embedder.Throw = new InvalidOperationException("embedder failed");

        await rig.SendAsync(Q);

        Assert.DoesNotContain(rig.Logs.GetSnapshot(), r => r.Id.Id == 2012);
    }

    [Fact]
    public async Task Metadata_is_resolved_consistently_under_concurrent_first_use()
    {
        using var rig = Rig.Create();
        await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => rig.SendAsync(Q), TestContext.Current.CancellationToken)));
        Assert.DoesNotContain(rig.Observer.Outcomes, o => o.BypassReason == BypassReason.ProviderUnknown);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "condition not reached; the provider was delayed by synchronous probe work");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    private sealed class ThrowingDisposeStream : IAsyncEnumerable<ChatResponseUpdate>
    {
        public IAsyncEnumerator<ChatResponseUpdate> GetAsyncEnumerator(CancellationToken cancellationToken = default) => new Enumerator();

        private sealed class Enumerator : IAsyncEnumerator<ChatResponseUpdate>
        {
            private int _n;

            public ChatResponseUpdate Current { get; private set; } = new();

            public ValueTask<bool> MoveNextAsync()
            {
                Current = new ChatResponseUpdate(ChatRole.Assistant, "part " + ++_n);
                return new ValueTask<bool>(true);
            }

            public ValueTask DisposeAsync() => throw new InvalidOperationException("dispose failed");
        }
    }

    private sealed class HangingCache(ISemdisCache inner) : ISemdisCache
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Name => inner.Name;

        /// <summary>Gets or sets work that runs synchronously inside <c>SetAsync</c>, on the caller's thread, before it returns its never-ending task.</summary>
        public Action? BeforeSet { get; set; }

        /// <summary>Gets or sets the task <c>SetAsync</c> returns; by default one that never completes.</summary>
        public Task<CacheEntry?> SetResult { get; set; } = new TaskCompletionSource<CacheEntry?>().Task;

        /// <summary>Gets the token the last <c>SetAsync</c> call received.</summary>
        public CancellationToken LastSetToken { get; set; }

        public ISemdisScopedCache ForScope(SemdisScope scope) => new HangingScoped(inner.ForScope(scope), this);

        public ValueTask<int> CompactAsync(CancellationToken cancellationToken = default) => inner.CompactAsync(cancellationToken);
    }

    private sealed class HangingScoped(ISemdisScopedCache inner, HangingCache owner) : ISemdisScopedCache
    {
        public long ScopeVersion => inner.ScopeVersion;

        public ValueTask<CacheLookupResult> GetAsync(string question, CancellationToken cancellationToken = default) => inner.GetAsync(question, cancellationToken);

        public ValueTask<CacheEntry?> SetAsync(string question, CachedResponse response, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        {
            owner.LastSetToken = cancellationToken;
            owner.Entered.TrySetResult();
            owner.BeforeSet?.Invoke();
            return new ValueTask<CacheEntry?>(owner.SetResult); // ignores the token; by default never completes
        }

        public ValueTask<CachedResponse> GetOrCreateAsync<TState>(string question, TState state, Func<TState, CancellationToken, ValueTask<CachedResponse>> factory, CacheEntryOptions? options = null, CancellationToken cancellationToken = default) =>
            inner.GetOrCreateAsync(question, state, factory, options, cancellationToken);

        public ValueTask<bool> RemoveAsync(Guid entryId, CancellationToken cancellationToken = default) => inner.RemoveAsync(entryId, cancellationToken);

        public ValueTask<int> RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) => inner.RemoveByTagAsync(tag, cancellationToken);

        public ValueTask<int> InvalidateScopeAsync(CancellationToken cancellationToken = default) => inner.InvalidateScopeAsync(cancellationToken);
    }
}
