using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Runtime;

namespace Semdis.Extensions.AI.Tests;

/// <summary>The pre-provider budget bounds the caller's wait even when the cache work blocks its thread synchronously.</summary>
public sealed class ServeBudgetTests
{
    private const string Q = "how do i return an item";
    private static readonly TimeSpan s_pastBudget = TimeSpan.FromMilliseconds(401);

    [Fact]
    public async Task Serve_answers_from_the_provider_while_a_synchronously_blocking_exact_lookup_still_runs()
    {
        using var rig = Rig.Serve();
        await rig.SendAsync(Q); // a hit exists, so serving it would be wrong only because the lookup is late
        using var block = new SyncBlock();
        rig.Store.OnFindExact = _ => block.Hold();

        await AssertBoundedAsync(rig, block, "answer 2", providerCalls: 2);
    }

    [Fact]
    public async Task Serve_answers_from_the_provider_while_a_synchronously_blocking_embedder_still_runs()
    {
        using var rig = Rig.Serve();
        using var block = new SyncBlock();
        rig.Embedder.Before = (_, _) =>
        {
            block.Hold();
            return ValueTask.CompletedTask;
        };

        await AssertBoundedAsync(rig, block, "answer 1", providerCalls: 1);
    }

    [Fact]
    public async Task Serve_answers_from_the_provider_while_a_synchronously_blocking_scope_resolver_still_runs()
    {
        using var rig = Rig.Serve();
        using var block = new SyncBlock();
        rig.Resolver.Resolve = (_, _) =>
        {
            block.Hold();
            return new ValueTask<ChatScopeResolution>(ChatScopeResolution.Resolved("tenant-A", "auth-1", "rev-1"));
        };

        await AssertBoundedAsync(rig, block, "answer 1", providerCalls: 1);
    }

    [Fact]
    public async Task Sequential_observe_calls_the_provider_while_a_synchronously_blocking_exact_lookup_still_runs()
    {
        using var rig = Rig.Create(o => o.ConcurrentProbe = false);
        await rig.SendAsync(Q);
        using var block = new SyncBlock();
        rig.Store.OnFindExact = _ => block.Hold();

        await AssertBoundedAsync(rig, block, "answer 2", providerCalls: 2);
    }

    [Fact]
    public async Task Serve_stream_starts_from_the_provider_while_a_synchronously_blocking_exact_lookup_still_runs()
    {
        using var rig = Rig.Serve();
        await rig.SendAsync(Q);
        using var block = new SyncBlock();
        rig.Store.OnFindExact = _ => block.Hold();

        IAsyncEnumerator<ChatResponseUpdate> stream = rig.Client.GetStreamingResponseAsync(Rig.Ask(Q), Rig.Opts(), TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        await using (stream.ConfigureAwait(false))
        {
            Task<bool> first = stream.MoveNextAsync().AsTask();
            await block.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            rig.Time.Advance(s_pastBudget);
            Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.False(block.Returned, "the caller waited for the blocked cache work");
            Assert.Equal("answer ", stream.Current.Text);
            Assert.Equal(2, rig.Inner.Calls);
        }
    }

    [Fact]
    public async Task Abandoned_probe_does_no_store_work_after_a_late_scope_resolver_returns()
    {
        var runner = new SignallingRunner();
        using var rig = Rig.Serve(deps: d => d.ProbeRunner = runner);
        using var block = new SyncBlock();
        rig.Resolver.Resolve = (_, _) =>
        {
            block.Hold();
            return new ValueTask<ChatScopeResolution>(ChatScopeResolution.Resolved("tenant-A", "auth-1", "rev-1"));
        };
        await AssertBoundedAsync(rig, block, "answer 1", providerCalls: 1);

        block.Release();
        ChatProbe probe = await runner.Finished.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(0, rig.Store.TotalCalls); // no scope version read, no lookup
        Assert.Equal(0, rig.Embedder.Calls);
        Assert.Equal("abandoned", probe.FallbackReason);
    }

    [Fact]
    public async Task Probe_of_a_cancelled_caller_does_no_store_work_after_the_scope_resolver_returns()
    {
        var runner = new SignallingRunner();
        using var rig = Rig.Serve(deps: d => d.ProbeRunner = runner);
        using var block = new SyncBlock();
        using var cts = new CancellationTokenSource();
        rig.Resolver.Resolve = (_, _) =>
        {
            block.Hold();
            return new ValueTask<ChatScopeResolution>(ChatScopeResolution.Resolved("tenant-A", "auth-1", "rev-1"));
        };

        Task<ChatResponse> request = rig.SendAsync(Q, cancellationToken: cts.Token);
        await block.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        block.Release();
        ChatProbe probe = await runner.Finished.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(0, rig.Store.TotalCalls);
        Assert.True(probe.CallerCanceled);
        Assert.Equal(0, rig.Inner.Calls);
    }

    private static async Task AssertBoundedAsync(Rig rig, SyncBlock block, string expected, int providerCalls)
    {
        // The request runs on the test's own thread: before the fix the blocked cache work ran inline here, so the call could not even return a task.
        Task<ChatResponse> request = rig.SendAsync(Q);
        await block.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        rig.Time.Advance(s_pastBudget);
        ChatResponse response = await request.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.False(block.Returned, "the caller waited for the blocked cache work");
        Assert.Equal(expected, response.Text);
        Assert.Equal(providerCalls, rig.Inner.Calls);
        ChatCacheOutcome outcome = rig.Observer.Outcomes[^1];
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, outcome.Kind);
        Assert.Equal("probe", outcome.FallbackStage);
        Assert.Equal("timeout", outcome.FallbackReason);
        Assert.Equal(ChatProviderResult.Succeeded, outcome.ProviderResult);
    }
}
