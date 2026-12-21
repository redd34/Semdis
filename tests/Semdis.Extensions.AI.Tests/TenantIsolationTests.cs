using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

public sealed class TenantIsolationTests
{
    private const string Q = "how do i return an item";

    [Fact]
    public async Task Resolver_called_per_request_not_captured_at_registration()
    {
        using var rig = Rig.Create();
        var tenant = new System.Runtime.CompilerServices.StrongBox<string>("tenant-A");
        rig.Resolver.Resolve = (_, _) => new ValueTask<ChatScopeResolution>(ChatScopeResolution.Resolved(tenant.Value!, "auth-1", "rev-1"));

        await rig.SendAsync(Q);
        tenant.Value = "tenant-B";
        await rig.SendAsync(Q);
        tenant.Value = "tenant-A";
        await rig.SendAsync(Q);

        Assert.Equal(3, rig.Resolver.Calls);
        Assert.Equal([ChatOutcomeKind.WouldMiss, ChatOutcomeKind.WouldMiss, ChatOutcomeKind.WouldHitExact], rig.Observer.Outcomes.Select(o => o.Kind));
    }

    [Theory]
    [InlineData("tenant")]
    [InlineData("authorization")]
    [InlineData("revision")]
    public async Task Different_tenant_authorization_or_revision_never_share_entries(string dimension)
    {
        using var rig = Rig.Create();
        var variant = new System.Runtime.CompilerServices.StrongBox<bool>(false);
        rig.Resolver.Resolve = (_, _) => new ValueTask<ChatScopeResolution>(ChatScopeResolution.Resolved(
            variant.Value && dimension == "tenant" ? "tenant-B" : "tenant-A",
            variant.Value && dimension == "authorization" ? "auth-2" : "auth-1",
            variant.Value && dimension == "revision" ? "rev-2" : "rev-1"));

        await rig.SendAsync(Q);
        variant.Value = true;
        await rig.SendAsync(Q);
        await rig.SendAsync("return an item how do i"); // even a semantically identical vector stays in its own partition
        variant.Value = false;
        await rig.SendAsync(Q);

        Assert.Equal(
            [ChatOutcomeKind.WouldMiss, ChatOutcomeKind.WouldMiss, ChatOutcomeKind.WouldHitSemantic, ChatOutcomeKind.WouldHitExact],
            rig.Observer.Outcomes.Select(o => o.Kind));
        Assert.Equal(2, (await rig.Store.GetStatsAsync(TestContext.Current.CancellationToken)).EntryCount);
    }

    [Fact]
    public async Task Concurrent_requests_with_different_resolver_outputs_do_not_cross()
    {
        using var rig = Rig.Create();
        var tenant = new AsyncLocal<string>();
        rig.Resolver.Resolve = (_, _) => new ValueTask<ChatScopeResolution>(ChatScopeResolution.Resolved(tenant.Value!, "auth-1", "rev-1"));
        rig.Inner.Respond = _ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "resp-" + tenant.Value)) { FinishReason = ChatFinishReason.Stop };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task[] tasks = Enumerable.Range(0, 100).Select(async i =>
        {
            tenant.Value = "tenant-" + (i % 5);
            await gate.Task;
            await rig.SendAsync(Q);
        }).ToArray();
        gate.SetResult();
        await Task.WhenAll(tasks);

        Assert.Equal(100, rig.Inner.Calls);
        for (int t = 0; t < 5; t++)
        {
            CacheLookupResult found = await rig.Store.Inner.FindExactAsync(rig.ScopeFor(Q, tenant: "tenant-" + t), Q, TestContext.Current.CancellationToken);
            Assert.True(found.IsHit);
            Assert.Equal("resp-tenant-" + t, found.Entry.Response.Text);
        }

        Assert.Equal(5, (await rig.Store.GetStatsAsync(TestContext.Current.CancellationToken)).EntryCount);
    }

    [Theory]
    [InlineData("instructions")]
    [InlineData("model")]
    [InlineData("topP")]
    public async Task Different_fingerprint_inputs_isolated(string change)
    {
        using var rig = Rig.Create();
        await rig.SendAsync(Q);
        ChatOptions other = Rig.Opts();
        switch (change)
        {
            case "instructions":
                other.Instructions = "Answer in French.";
                break;
            case "model":
                other.ModelId = "model-b";
                break;
            default:
                other.TopP = 0.5f;
                break;
        }

        await rig.SendAsync(Q, other);

        Assert.Equal(ChatOutcomeKind.WouldMiss, rig.Observer.Outcomes[1].Kind);
        Assert.Equal(2, (await rig.Store.GetStatsAsync(TestContext.Current.CancellationToken)).EntryCount);
    }

    [Fact]
    public async Task Invalidating_a_scope_makes_the_next_request_a_miss()
    {
        using var rig = Rig.Create();
        await rig.SendAsync(Q);
        Assert.Equal(1, await rig.Store.Inner.RemoveScopeAsync(rig.ScopeFor(Q), TestContext.Current.CancellationToken));

        await rig.SendAsync(Q);

        Assert.Equal(ChatOutcomeKind.WouldMiss, rig.Observer.Outcomes[1].Kind);
    }
}
