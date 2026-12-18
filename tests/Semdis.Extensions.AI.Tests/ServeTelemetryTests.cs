using Semdis.Extensions.AI.Verification;

namespace Semdis.Extensions.AI.Tests;

public sealed class ServeTelemetryTests
{
    private const string Q = "how do i return an item";

    [Fact]
    public async Task Served_hits_are_counted_with_outcome_served_match_and_mode_serve()
    {
        using var rig = Rig.Serve();
        await rig.SendAsync(Q);
        await rig.SendAsync(Q);
        await rig.SendAsync("return an item how do i");

        Assert.Equal(1, rig.Metrics.Sum("semdis.chat.requests", ("semdis.outcome", "served"), ("semdis.match", "exact"), ("semdis.mode", "serve")));
        Assert.Equal(1, rig.Metrics.Sum("semdis.chat.requests", ("semdis.outcome", "served"), ("semdis.match", "semantic"), ("semdis.mode", "serve")));
        Assert.Equal(1, rig.Metrics.Sum("semdis.chat.requests", ("semdis.outcome", "would_miss"), ("semdis.mode", "serve")));
    }

    [Fact]
    public async Task Rejected_hits_are_counted_and_the_rejection_code_is_never_a_metric_tag()
    {
        using var rig = Rig.Serve(deps: d => d.Verifier = ScriptedVerifier.Rejecting("some_unbounded_code_123"));
        await rig.SendAsync(Q);
        await rig.SendAsync(Q);

        Assert.Equal(1, rig.Metrics.Sum("semdis.chat.requests", ("semdis.outcome", "hit_rejected"), ("semdis.mode", "serve")));
        Assert.DoesNotContain(rig.Metrics.All, m => m.Tags.Values.Any(v => Equals(v, "some_unbounded_code_123")));
    }

    [Fact]
    public async Task Semantic_serves_feed_the_similarity_histogram()
    {
        using var rig = Rig.Serve();
        await rig.SendAsync(Q);
        await rig.SendAsync("return an item how do i");

        Assert.Single(rig.Metrics.Of("semdis.chat.similarity"));
    }

    [Fact]
    public async Task Served_requests_record_no_provider_duration_and_no_tokens()
    {
        using var rig = Rig.Serve();
        await rig.SendAsync(Q);
        int providerDurations = rig.Metrics.Of("semdis.chat.provider.duration").Count();
        double tokens = rig.Metrics.Sum("semdis.chat.tokens");

        await rig.SendAsync(Q);

        Assert.Equal(providerDurations, rig.Metrics.Of("semdis.chat.provider.duration").Count());
        Assert.Equal(tokens, rig.Metrics.Sum("semdis.chat.tokens"));
    }

    [Fact]
    public async Task Mode_gauge_reports_two_for_serve()
    {
        using var rig = Rig.Serve();

        rig.Metrics.Poll();

        Assert.Equal(2, rig.Metrics.Of("semdis.chat.mode").Last().Value);
    }

    [Fact]
    public async Task Activity_carries_the_served_outcome()
    {
        using var rig = Rig.Serve();
        await rig.SendAsync(Q);
        await rig.SendAsync(Q);

        Assert.Contains(rig.Activities.Stopped, a => a.GetTagItem("semdis.cache.name") as string == rig.Name && a.GetTagItem("semdis.outcome") as string == "served" && a.GetTagItem("semdis.mode") as string == "serve");
    }

    [Fact]
    public async Task Observer_base_routes_served_and_rejected_outcomes_to_their_own_hooks()
    {
        var observer = new HookObserver();
        ScriptedVerifier verifier = ScriptedVerifier.Accepting();
        using var rig = Rig.Serve(deps: d =>
        {
            d.Observers.Add(observer);
            d.Verifier = verifier;
        });
        await rig.SendAsync(Q);
        await rig.SendAsync(Q);
        verifier.Script = (_, _) => new ValueTask<ChatHitVerdict>(ChatHitVerdict.Reject());
        await rig.SendAsync(Q);

        Assert.Equal(["miss", "served", "rejected"], observer.Calls);
    }

    private sealed class HookObserver : SemdisChatObserverBase
    {
        public List<string> Calls { get; } = [];

        protected override void OnWouldMiss(in ChatCacheOutcome outcome) => Calls.Add("miss");

        protected override void OnServed(in ChatCacheOutcome outcome) => Calls.Add("served");

        protected override void OnHitRejected(in ChatCacheOutcome outcome) => Calls.Add("rejected");

        protected override void OnWouldHit(in ChatCacheOutcome outcome) => Calls.Add("wouldhit");
    }
}
