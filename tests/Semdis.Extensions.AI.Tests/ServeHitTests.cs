using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

public sealed class ServeHitTests
{
    private const string Q = "how do i return an item";

    [Fact]
    public async Task Exact_hit_is_served_without_calling_the_provider()
    {
        using var rig = Rig.Serve();
        ChatResponse first = await rig.SendAsync(Q);
        int embedsAfterFirst = rig.Embedder.Calls;

        ChatResponse second = await rig.SendAsync(Q);

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal("answer 1", first.Text);
        Assert.Equal("answer 1", second.Text);
        Assert.Equal(embedsAfterFirst, rig.Embedder.Calls); // an exact hit needs no embedding
        ChatCacheOutcome outcome = rig.Observer.Outcomes[1];
        Assert.Equal(ChatOutcomeKind.ServedExact, outcome.Kind);
        Assert.Equal(CacheMatchKind.Exact, outcome.MatchKind);
        Assert.Equal(ChatProviderResult.NotCalled, outcome.ProviderResult);
        Assert.Equal(ChatAdmissionResult.NotApplicable, outcome.Admission);
        Assert.Equal(SemdisChatMode.Serve, outcome.Mode);
    }

    [Fact]
    public async Task Semantic_hit_is_served_without_calling_the_provider()
    {
        using var rig = Rig.Serve();
        await rig.SendAsync(Q);

        ChatResponse second = await rig.SendAsync("return an item how do i");

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal("answer 1", second.Text);
        ChatCacheOutcome outcome = rig.Observer.Outcomes[1];
        Assert.Equal(ChatOutcomeKind.ServedSemantic, outcome.Kind);
        Assert.True(outcome.Similarity >= 0.9f);
        Assert.Equal("semantic", second.AdditionalProperties![ServedMatch]);
    }

    [Fact]
    public async Task Served_response_is_one_assistant_message_marked_as_served()
    {
        using var rig = Rig.Serve();
        await rig.SendAsync(Q);

        ChatResponse served = await rig.SendAsync(Q);

        ChatMessage message = Assert.Single(served.Messages);
        Assert.Equal(ChatRole.Assistant, message.Role);
        Assert.Equal(ChatFinishReason.Stop, served.FinishReason);
        Assert.Null(served.Usage);
        Assert.Null(served.ModelId);
        Assert.True((bool)served.AdditionalProperties![ServedFlag]!);
        Assert.Equal("exact", served.AdditionalProperties[ServedMatch]);
    }

    [Fact]
    public async Task A_provider_response_is_never_marked_as_served()
    {
        using var rig = Rig.Serve();

        ChatResponse fresh = await rig.SendAsync(Q);

        Assert.True(fresh.AdditionalProperties is null || !fresh.AdditionalProperties.ContainsKey(ServedFlag));
    }

    [Fact]
    public async Task An_entry_admitted_in_observe_is_served_after_switching_to_serve()
    {
        using var rig = Rig.Create();
        await rig.SendAsync(Q);
        Assert.Equal(1, rig.Inner.Calls);

        rig.Options.Set(new SemdisChatOptions { Mode = SemdisChatMode.Serve }, rig.Name);
        ChatResponse served = await rig.SendAsync(Q);

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal("answer 1", served.Text);
        Assert.Equal(ChatOutcomeKind.ServedExact, rig.Observer.Outcomes[1].Kind);
    }

    [Fact]
    public async Task Observe_mode_still_never_serves()
    {
        using var rig = Rig.Create();
        await rig.SendAsync(Q);

        ChatResponse second = await rig.SendAsync(Q);

        Assert.Equal(2, rig.Inner.Calls);
        Assert.Equal("answer 2", second.Text);
        Assert.Equal(ChatOutcomeKind.WouldHitExact, rig.Observer.Outcomes[1].Kind);
    }

    private const string ServedFlag = "semdis.served";
    private const string ServedMatch = "semdis.served.match";
}
