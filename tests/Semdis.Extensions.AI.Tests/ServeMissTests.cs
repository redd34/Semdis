using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

public sealed class ServeMissTests
{
    private const string Q = "how do i return an item";

    [Fact]
    public async Task Miss_calls_the_provider_once_admits_the_answer_and_the_next_call_is_served()
    {
        using var rig = Rig.Serve();

        ChatResponse first = await rig.SendAsync(Q);

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Same(rig.Inner.LastResponse, first);
        ChatCacheOutcome miss = rig.Observer.Single;
        Assert.Equal(ChatOutcomeKind.WouldMiss, miss.Kind);
        Assert.Equal(SemdisChatMode.Serve, miss.Mode);
        Assert.Equal(ChatAdmissionResult.Stored, miss.Admission);
        CacheEntry entry = (await rig.Store.Inner.FindExactAsync(rig.ScopeFor(Q), Q, TestContext.Current.CancellationToken)).Entry!;
        Assert.Contains("semdis:serve", entry.Tags);

        ChatResponse second = await rig.SendAsync(Q);
        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal("answer 1", second.Text);
    }

    [Fact]
    public async Task Ineligible_request_calls_the_provider_once_and_never_touches_the_cache()
    {
        using var rig = Rig.Serve();

        ChatResponse response = await rig.Client.GetResponseAsync(Rig.Ask(Q), Rig.Opts(temperature: 1.5f), TestContext.Current.CancellationToken);

        Assert.Equal("answer 1", response.Text);
        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal(ChatOutcomeKind.Bypassed, rig.Observer.Single.Kind);
        Assert.Equal(0, rig.Store.TotalCalls);
    }

    [Fact]
    public async Task Cache_stage_failure_calls_the_provider_once_and_never_fails_the_caller()
    {
        using var rig = Rig.Serve();
        rig.Store.OnFindExact = _ => throw new InvalidOperationException("store down");

        ChatResponse response = await rig.SendAsync(Q);

        Assert.Equal("answer 1", response.Text);
        Assert.Equal(1, rig.Inner.Calls);
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, outcome.Kind);
        Assert.Equal("exact", outcome.FallbackStage);
    }

    [Fact]
    public async Task Probe_that_never_finishes_falls_back_to_the_provider_within_the_budget()
    {
        using var rig = Rig.Serve();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Embedder.Before = async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };
        DateTimeOffset start = rig.Time.GetUtcNow();

        Task<ChatResponse> request = rig.SendAsync(Q);
        await entered.Task;
        Assert.Equal(0, rig.Inner.Calls); // the provider waits for the probe in serve mode
        rig.Time.Advance(TimeSpan.FromMilliseconds(401));
        ChatResponse response = await request;

        Assert.Equal("answer 1", response.Text);
        Assert.Equal(1, rig.Inner.Calls);
        Assert.True(rig.Time.GetUtcNow() - start < TimeSpan.FromMilliseconds(500));
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, outcome.Kind);
        Assert.Equal("probe", outcome.FallbackStage);
        Assert.Equal("timeout", outcome.FallbackReason);
        Assert.Equal(0, rig.Store.StoreCalls);
    }

    [Fact]
    public async Task Provider_exception_propagates_unchanged_and_nothing_is_stored()
    {
        using var rig = Rig.Serve();
        var boom = new InvalidOperationException("provider down");
        rig.Inner.Throw = boom;

        InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.SendAsync(Q));

        Assert.Same(boom, thrown);
        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal(0, rig.Store.StoreCalls);
        Assert.Equal(ChatProviderResult.Failed, rig.Observer.Single.ProviderResult);
    }

    [Fact]
    public async Task Answer_that_admission_rejects_is_not_stored_and_not_served_later()
    {
        using var rig = Rig.Serve();
        rig.Inner.FinishReason = ChatFinishReason.Length;

        await rig.SendAsync(Q);
        await rig.SendAsync(Q);

        Assert.Equal(2, rig.Inner.Calls);
        Assert.Equal(0, rig.Store.StoreCalls);
    }
}
