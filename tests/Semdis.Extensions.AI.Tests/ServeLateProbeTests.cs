using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

/// <summary>A probe that finishes after the budget is discarded for good: no later path brings it back into the outcome.</summary>
public sealed class ServeLateProbeTests
{
    private const string Q = "how do i return an item";

    [Fact]
    public async Task Late_probe_stays_discarded_when_the_provider_then_throws()
    {
        var runner = new SignallingRunner();
        using Rig rig = await LateRigAsync(runner);
        rig.Inner.BeforeResponse = async (_, _) =>
        {
            await WaitUntilAsync(() => runner.Released); // the late probe has fully ended before the call fails
            throw new InvalidOperationException("provider down");
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.SendAsync(Q));

        AssertDiscarded(rig);
    }

    [Fact]
    public async Task Late_probe_stays_discarded_when_a_stream_is_stopped_early()
    {
        var runner = new SignallingRunner();
        using Rig rig = await LateRigAsync(runner);
        rig.Inner.BeforeResponse = (_, _) => WaitUntilAsync(() => runner.Released);

        IAsyncEnumerator<ChatResponseUpdate> stream = rig.Client.GetStreamingResponseAsync(Rig.Ask(Q), Rig.Opts(), TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        await using (stream.ConfigureAwait(false))
        {
            Assert.True(await stream.MoveNextAsync());
        }

        AssertDiscarded(rig);
    }

    // A warm exact hit, a 15 ms budget and two stages of 9 ms each: every stage meets its own deadline, the probe as a whole is late.
    private static async Task<Rig> LateRigAsync(SignallingRunner runner)
    {
        Rig rig = Rig.Serve(
            o =>
            {
                o.Timeouts.TotalPreProviderBudget = TimeSpan.FromMilliseconds(15);
                o.Timeouts.ScopeResolution = TimeSpan.FromMilliseconds(10);
                o.Timeouts.ExactLookup = TimeSpan.FromMilliseconds(10);
                o.Timeouts.Embedding = TimeSpan.FromMilliseconds(10);
                o.Timeouts.SemanticLookup = TimeSpan.FromMilliseconds(10);
            },
            deps: d => d.ProbeRunner = runner);
        await rig.SendAsync(Q);
        rig.Resolver.Resolve = (_, _) =>
        {
            rig.Time.Advance(TimeSpan.FromMilliseconds(9));
            return new ValueTask<ChatScopeResolution>(ChatScopeResolution.Resolved("tenant-A", "auth-1", "rev-1"));
        };
        rig.Store.OnFindExact = _ => rig.Time.Advance(TimeSpan.FromMilliseconds(9));
        return rig;
    }

    private static void AssertDiscarded(Rig rig)
    {
        ChatCacheOutcome outcome = rig.Observer.Outcomes[^1];
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, outcome.Kind);
        Assert.Equal("probe", outcome.FallbackStage);
        Assert.Equal("timeout", outcome.FallbackReason);
        Assert.Null(outcome.Similarity);
        Assert.Null(outcome.MatchedEntryId);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 1000 && !condition(); i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }
}
