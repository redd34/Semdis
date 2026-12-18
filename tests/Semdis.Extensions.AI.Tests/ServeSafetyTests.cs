using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

public sealed class ServeSafetyTests
{
    private const string Q = "how do i return an item";

    [Theory]
    [InlineData("tenant")]
    [InlineData("authorization")]
    [InlineData("revision")]
    public async Task Another_tenant_authorization_or_revision_never_receives_a_served_answer(string dimension)
    {
        using var rig = Rig.Serve();
        var variant = new System.Runtime.CompilerServices.StrongBox<bool>(false);
        rig.Resolver.Resolve = (_, _) => new ValueTask<ChatScopeResolution>(ChatScopeResolution.Resolved(
            variant.Value && dimension == "tenant" ? "tenant-B" : "tenant-A",
            variant.Value && dimension == "authorization" ? "auth-2" : "auth-1",
            variant.Value && dimension == "revision" ? "rev-2" : "rev-1"));
        rig.Inner.Respond = n => new ChatResponse(new ChatMessage(ChatRole.Assistant, (variant.Value ? "B-" : "A-") + n)) { FinishReason = ChatFinishReason.Stop };

        ChatResponse a = await rig.SendAsync(Q);
        variant.Value = true;
        ChatResponse b = await rig.SendAsync(Q);
        ChatResponse bSemantic = await rig.SendAsync("return an item how do i");
        variant.Value = false;
        ChatResponse aAgain = await rig.SendAsync(Q);

        Assert.Equal("A-1", a.Text);
        Assert.Equal("B-2", b.Text);
        Assert.Equal("B-2", bSemantic.Text); // served from B's own partition
        Assert.Equal("A-1", aAgain.Text);
        Assert.Equal(2, rig.Inner.Calls);
        Assert.Equal([ChatOutcomeKind.WouldMiss, ChatOutcomeKind.WouldMiss, ChatOutcomeKind.ServedSemantic, ChatOutcomeKind.ServedExact], rig.Observer.Outcomes.Select(o => o.Kind));
    }

    [Fact]
    public async Task Unresolved_scope_calls_the_provider_and_serves_nothing()
    {
        using var rig = Rig.Serve();
        await rig.SendAsync(Q);
        rig.Resolver.Resolve = (_, _) => new ValueTask<ChatScopeResolution>(ChatScopeResolution.Unresolved("no_tenant"));

        ChatResponse response = await rig.SendAsync(Q);

        Assert.Equal("answer 2", response.Text);
        Assert.Equal(ChatOutcomeKind.Bypassed, rig.Observer.Outcomes[1].Kind);
    }

    [Fact]
    public async Task Bypass_mode_never_serves_even_with_a_warm_cache()
    {
        using var rig = Rig.Serve();
        await rig.SendAsync(Q);
        rig.Options.Set(new SemdisChatOptions { Mode = SemdisChatMode.Bypass }, rig.Name);

        ChatResponse response = await rig.SendAsync(Q);

        Assert.Equal("answer 2", response.Text);
        Assert.Equal(2, rig.Inner.Calls);
        Assert.Single(rig.Observer.Outcomes); // bypass mode publishes nothing
    }

    [Fact]
    public async Task Bypass_rules_still_bypass_in_serve_mode()
    {
        using var rig = Rig.Serve();
        await rig.SendAsync(Q);
        var withTools = new ChatOptions { Temperature = 0f, Tools = [AIFunctionFactory.Create(() => "x", "f")] };

        ChatResponse response = await rig.Client.GetResponseAsync(Rig.Ask(Q), withTools, TestContext.Current.CancellationToken);

        Assert.Equal("answer 2", response.Text);
        Assert.Equal(ChatOutcomeKind.Bypassed, rig.Observer.Outcomes[1].Kind);
        Assert.Equal("tools", rig.Observer.Outcomes[1].BypassReason?.Code);
    }

    [Fact]
    public async Task Unset_temperature_still_bypasses_by_default()
    {
        using var rig = Rig.Serve();

        await rig.Client.GetResponseAsync(Rig.Ask(Q), new ChatOptions { ModelId = "m" }, TestContext.Current.CancellationToken);
        await rig.Client.GetResponseAsync(Rig.Ask(Q), new ChatOptions { ModelId = "m" }, TestContext.Current.CancellationToken);

        Assert.Equal(2, rig.Inner.Calls);
        Assert.All(rig.Observer.Outcomes, o => Assert.Equal(ChatOutcomeKind.Bypassed, o.Kind));
    }

    [Fact]
    public async Task A_live_mode_flip_between_observe_serve_and_bypass_takes_effect_on_the_next_request()
    {
        using var rig = Rig.Create();
        await rig.SendAsync(Q);                                                             // observe: miss, admitted
        rig.Options.Set(new SemdisChatOptions { Mode = SemdisChatMode.Serve }, rig.Name);
        ChatResponse served = await rig.SendAsync(Q);                                       // serve: hit
        rig.Options.Set(new SemdisChatOptions { Mode = SemdisChatMode.Observe }, rig.Name);
        ChatResponse observed = await rig.SendAsync(Q);                                     // observe: would-hit, provider called

        Assert.Equal("answer 1", served.Text);
        Assert.Equal("answer 2", observed.Text);
        Assert.Equal(2, rig.Inner.Calls);
        Assert.Equal([ChatOutcomeKind.WouldMiss, ChatOutcomeKind.ServedExact, ChatOutcomeKind.WouldHitExact], rig.Observer.Outcomes.Select(o => o.Kind));
    }

    [Fact]
    public async Task Concurrent_probe_setting_is_ignored_in_serve_mode()
    {
        using var rig = Rig.Serve(o => o.ConcurrentProbe = true);
        await rig.SendAsync(Q);

        ChatResponse served = await rig.SendAsync(Q);

        Assert.Equal("answer 1", served.Text);
        Assert.Equal(1, rig.Inner.Calls);
    }

    [Fact]
    public async Task Serve_mode_records_the_serve_mode_on_a_would_miss()
    {
        using var rig = Rig.Serve();

        await rig.SendAsync(Q);

        Assert.Equal(1, rig.Metrics.Sum("semdis.chat.requests", ("semdis.mode", "serve"), ("semdis.outcome", "would_miss")));
    }
}
