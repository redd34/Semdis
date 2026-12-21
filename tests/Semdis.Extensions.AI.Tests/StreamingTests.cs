using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

public sealed class StreamingTests
{
    private const string Q = "how do i return an item";

    [Fact]
    public async Task Passthrough_preserves_updates_order_and_identity_no_buffering()
    {
        using var rig = Rig.Create();
        ChatResponseUpdate[] updates = [new(ChatRole.Assistant, "one "), new(ChatRole.Assistant, "two "), new(ChatRole.Assistant, "three") { FinishReason = ChatFinishReason.Stop }];
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Inner.Updates = _ => updates;
        rig.Inner.AfterUpdate = (_, update) => ReferenceEquals(update, updates[0]) ? gate.Task : Task.CompletedTask;

        await using IAsyncEnumerator<ChatResponseUpdate> e = rig.Client.GetStreamingResponseAsync(Rig.Ask(Q), Rig.Opts(), TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);

        Assert.True(await e.MoveNextAsync());
        Assert.Same(updates[0], e.Current); // update 1 is seen while the provider is still blocked before update 2
        ValueTask<bool> second = e.MoveNextAsync();
        Assert.False(second.IsCompleted);
        gate.SetResult();
        Assert.True(await second);
        Assert.Same(updates[1], e.Current);
        Assert.True(await e.MoveNextAsync());
        Assert.Same(updates[2], e.Current);
        Assert.Equal(0, rig.Store.StoreCalls);
        Assert.False(await e.MoveNextAsync());
        Assert.Equal(1, rig.Inner.Calls);
    }

    [Fact]
    public async Task Admits_only_after_clean_completion()
    {
        using var rig = Rig.Create();
        await using IAsyncEnumerator<ChatResponseUpdate> e = rig.Client.GetStreamingResponseAsync(Rig.Ask(Q), Rig.Opts(), TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);

        Assert.True(await e.MoveNextAsync());
        Assert.Equal(0, rig.Store.StoreCalls);
        Assert.True(await e.MoveNextAsync());
        Assert.Equal(0, rig.Store.StoreCalls);
        Assert.False(await e.MoveNextAsync());

        Assert.Equal(1, rig.Store.StoreCalls);
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.True(outcome.Streaming);
        Assert.Equal(ChatAdmissionResult.Stored, outcome.Admission);
        Assert.Equal(CacheMatchKind.Exact, (await rig.Store.Inner.FindExactAsync(StoredScope(rig), Q, TestContext.Current.CancellationToken)).MatchKind);
        Assert.Equal("answer 1", (await rig.Store.Inner.FindExactAsync(StoredScope(rig), Q, TestContext.Current.CancellationToken)).Entry!.Response.Text);
    }

    [Fact]
    public async Task Early_break_does_not_store()
    {
        using var rig = Rig.Create();
        await using (IAsyncEnumerator<ChatResponseUpdate> enumerator = rig.Client.GetStreamingResponseAsync(Rig.Ask(Q), Rig.Opts(), TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken))
        {
            Assert.True(await enumerator.MoveNextAsync(), "stream produced no update to break after");
        }

        Assert.Equal(0, rig.Store.StoreCalls);
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(ChatProviderResult.Abandoned, outcome.ProviderResult);
        Assert.Equal(ChatAdmissionResult.NotApplicable, outcome.Admission);
    }

    [Fact]
    public async Task Caller_cancel_does_not_store_and_throws_oce()
    {
        using var rig = Rig.Create();
        using var cts = new CancellationTokenSource();
        rig.Inner.AfterUpdate = (_, _) => cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (ChatResponseUpdate update in rig.Client.GetStreamingResponseAsync(Rig.Ask(Q), Rig.Opts(), cts.Token))
            {
                Assert.NotNull(update);
            }
        });

        Assert.Equal(0, rig.Store.StoreCalls);
        Assert.Equal(ChatProviderResult.Canceled, rig.Observer.Single.ProviderResult);
    }

    [Fact]
    public async Task Provider_throws_midstream_propagates_and_does_not_store()
    {
        using var rig = Rig.Create();
        var failure = new InvalidOperationException("boom");
        rig.Inner.Throw = failure;

        InvalidOperationException caught = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.StreamAsync(Q));

        Assert.Same(failure, caught);
        Assert.Equal(0, rig.Store.StoreCalls);
        Assert.Equal(ChatProviderResult.Failed, rig.Observer.Single.ProviderResult);
        Assert.Equal(1, rig.Inner.Calls);
    }

    [Theory]
    [InlineData("length")]
    [InlineData("missing")]
    [InlineData("functioncall")]
    [InlineData("oversize")]
    public async Task Incomplete_or_unsuitable_streams_are_not_stored(string kind)
    {
        using var rig = Rig.Create(o => o.MaxStreamBufferChars = 10);
        rig.Inner.Updates = _ => kind switch
        {
            "length" => [new ChatResponseUpdate(ChatRole.Assistant, "ok") { FinishReason = ChatFinishReason.Length }],
            "missing" => [new ChatResponseUpdate(ChatRole.Assistant, "ok")],
            "functioncall" => [new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("1", "f")]) { FinishReason = ChatFinishReason.Stop }],
            _ => [new ChatResponseUpdate(ChatRole.Assistant, new string('x', 11)) { FinishReason = ChatFinishReason.Stop }],
        };

        List<ChatResponseUpdate> received = await rig.StreamAsync(Q);

        Assert.Single(received);
        Assert.Equal(0, rig.Store.StoreCalls);
    }

    [Fact]
    public async Task Exact_repeat_calls_inner_each_time()
    {
        using var rig = Rig.Create();
        await rig.StreamAsync(Q);

        List<ChatResponseUpdate> second = await rig.StreamAsync(Q);

        Assert.Equal(2, rig.Inner.Calls);
        Assert.Equal("answer 2", string.Concat(second.Select(u => u.Text)));
        Assert.Equal(ChatOutcomeKind.WouldHitExact, rig.Observer.Outcomes[1].Kind);
    }

    [Fact]
    public async Task Streaming_disabled_bypasses_with_zero_work()
    {
        using var rig = Rig.Create(o => o.ObserveStreaming = false);

        await rig.StreamAsync(Q);

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal(0, rig.Store.TotalCalls);
        Assert.Equal(0, rig.Embedder.Calls);
        Assert.Equal(0, rig.Resolver.Calls);
        Assert.Equal(BypassReason.StreamingDisabled, rig.Observer.Single.BypassReason);
    }

    [Fact]
    public async Task Bypassed_stream_returns_inner_stream_directly()
    {
        using var rig = Rig.Create(o => o.ObserveStreaming = false);
        rig.Inner.FixedStream = Fixed();

        IAsyncEnumerable<ChatResponseUpdate> stream = rig.Client.GetStreamingResponseAsync(Rig.Ask(Q), Rig.Opts(), TestContext.Current.CancellationToken);

        Assert.Same(rig.Inner.FixedStream, stream);
        await Task.CompletedTask;

        static async IAsyncEnumerable<ChatResponseUpdate> Fixed()
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, "x");
            await Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Cache_failure_leaves_stream_unaffected()
    {
        using var rig = Rig.Create();
        rig.Embedder.Throw = new InvalidOperationException("embedder down");

        List<ChatResponseUpdate> received = await rig.StreamAsync(Q);

        Assert.Equal("answer 1", string.Concat(received.Select(u => u.Text)));
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, rig.Observer.Single.Kind);
        Assert.Equal(0, rig.Store.StoreCalls);
    }

    private static CacheScope StoredScope(Rig rig)
    {
        // The request context is the fingerprint of the exact request the test sent.
        var view = new ChatRequestView(rig.Name, Rig.Ask(Q).ToList(), Rig.Opts(), rig.Inner.Metadata, isStreaming: true, rig.Options.CurrentValue);
        Assert.True(new Sha256ChatRequestFingerprinter().TryCompute(view, rig.Embedder.Identity, out ChatFingerprint fingerprint));
        return new SemdisScope { TenantId = "tenant-A", AuthorizationScope = "auth-1", KnowledgeRevision = "rev-1", RequestContext = fingerprint.Value }.Bind(rig.Embedder.Identity);
    }
}
