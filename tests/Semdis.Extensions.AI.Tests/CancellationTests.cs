using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

public sealed class CancellationTests
{
    private const string Q = "how do i return an item";

    [Fact]
    public async Task Cancelled_before_call_throws_oce_without_calling_inner_in_sequential_mode()
    {
        using var rig = Rig.Create(o => o.ConcurrentProbe = false);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.SendAsync(Q, cancellationToken: cts.Token));

        Assert.Equal(0, rig.Inner.Calls);
        Assert.Equal(0, rig.Store.StoreCalls);
        Assert.Equal(ChatProviderResult.NotCalled, rig.Observer.Single.ProviderResult);
    }

    [Fact]
    public async Task Cancelled_during_embedding_in_sequential_mode_does_not_call_inner()
    {
        using var rig = Rig.Create(o => o.ConcurrentProbe = false);
        using var cts = new CancellationTokenSource();
        rig.Embedder.Before = async (_, ct) =>
        {
            await cts.CancelAsync();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.SendAsync(Q, cancellationToken: cts.Token));

        Assert.Equal(0, rig.Inner.Calls);
        Assert.Equal(0, rig.Store.StoreCalls);
    }

    [Fact]
    public async Task Cancelled_during_provider_call_propagates_oce_stores_nothing_outcome_canceled()
    {
        using var rig = Rig.Create();
        using var cts = new CancellationTokenSource();
        rig.Inner.BeforeResponse = async (_, ct) =>
        {
            await cts.CancelAsync();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.SendAsync(Q, cancellationToken: cts.Token));

        Assert.Equal(0, rig.Store.StoreCalls);
        Assert.Equal(ChatProviderResult.Canceled, rig.Observer.Single.ProviderResult);
        Assert.Equal(1, rig.Inner.Calls);
    }

    [Fact]
    public async Task Provider_receives_the_callers_own_token()
    {
        using var rig = Rig.Create();
        using var cts = new CancellationTokenSource();

        await rig.SendAsync(Q, cancellationToken: cts.Token);

        Assert.Equal(cts.Token, rig.Inner.LastToken);
    }

    [Fact]
    public async Task Our_deadline_never_reported_as_caller_cancellation()
    {
        using var rig = Rig.Create();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Resolver.Resolve = async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return default;
        };

        Task<ChatResponse> request = rig.SendAsync(Q);
        await entered.Task;
        rig.Time.Advance(TimeSpan.FromMilliseconds(51));

        ChatResponse response = await request; // completes normally: no OperationCanceledException from our own token

        Assert.Same(rig.Inner.LastResponse, response);
        Assert.Equal("scope_timeout", rig.Observer.Single.BypassReason?.Code);
    }

    public static TheoryData<string> ProviderFailures => ["invalid", "http", "timeout", "own_oce", "aggregate"];

    [Theory]
    [MemberData(nameof(ProviderFailures))]
    public async Task Provider_exception_types_propagate_unchanged(string kind)
    {
        using var rig = Rig.Create();
        Exception failure = kind switch
        {
            "http" => new HttpRequestException("503"),
            "timeout" => new TimeoutException("slow"),
            "own_oce" => new OperationCanceledException("provider-side cancel"),
            "aggregate" => new AggregateException(new InvalidOperationException("inner")),
            _ => new InvalidOperationException("bad"),
        };
        rig.Inner.Throw = failure;

        Exception caught = await Assert.ThrowsAnyAsync<Exception>(() => rig.SendAsync(Q));

        Assert.Same(failure, caught);
        Assert.Equal(1, rig.Inner.Calls); // never retried
        Assert.Equal(0, rig.Store.StoreCalls);
    }

    [Fact]
    public async Task Provider_never_retried()
    {
        using var rig = Rig.Create();
        rig.Inner.Throw = new HttpRequestException("503");

        await Assert.ThrowsAsync<HttpRequestException>(() => rig.SendAsync(Q));

        Assert.Equal(1, rig.Inner.Calls);
    }
}
