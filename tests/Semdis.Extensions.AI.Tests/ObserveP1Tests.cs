using Microsoft.Extensions.AI;
using Semdis.InMemory;

namespace Semdis.Extensions.AI.Tests;

public sealed class ObserveP1Tests
{
    [Fact]
    public async Task Single_request_calls_inner_once_and_returns_same_response_instance()
    {
        using var rig = Rig.Create();
        IList<ChatMessage> messages = Rig.Ask("how do i return an item");
        ChatOptions options = Rig.Opts();

        ChatResponse response = await rig.Client.GetResponseAsync(messages, options, TestContext.Current.CancellationToken);

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Same(rig.Inner.LastResponse, response);
        Assert.Same(messages, rig.Inner.LastMessages);
        Assert.Same(options, rig.Inner.LastOptions);
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(ChatOutcomeKind.WouldMiss, outcome.Kind);
        Assert.Equal(ChatAdmissionResult.Stored, outcome.Admission);
        Assert.Equal(ChatProviderResult.Succeeded, outcome.ProviderResult);
    }

    [Fact]
    public async Task Exact_repeat_calls_inner_each_time_and_reports_would_hit_exact()
    {
        using var rig = Rig.Create();
        await rig.SendAsync("how do i return an item");
        int embedsAfterFirst = rig.Embedder.Calls;

        ChatResponse second = await rig.SendAsync("how do i return an item");

        Assert.Equal(2, rig.Inner.Calls);
        Assert.Equal("answer 2", second.Text);
        Assert.Equal(embedsAfterFirst, rig.Embedder.Calls);
        Assert.Equal(ChatOutcomeKind.WouldHitExact, rig.Observer.Outcomes[1].Kind);
        Assert.Equal(CacheMatchKind.Exact, rig.Observer.Outcomes[1].MatchKind);
    }

    [Fact]
    public async Task Semantic_repeat_calls_inner_each_time_and_reports_would_hit_semantic()
    {
        using var rig = Rig.Create();
        await rig.SendAsync("how do i return an item");

        await rig.SendAsync("return an item how do i");

        Assert.Equal(2, rig.Inner.Calls);
        ChatCacheOutcome second = rig.Observer.Outcomes[1];
        Assert.Equal(ChatOutcomeKind.WouldHitSemantic, second.Kind);
        Assert.True(second.Similarity >= 0.9f);
        Assert.Equal(1, (await rig.Store.GetStatsAsync(TestContext.Current.CancellationToken)).EntryCount);
        Assert.Equal(ChatAdmissionResult.SkippedWouldHit, second.Admission);
    }

    [Fact]
    public async Task Fifty_simultaneous_duplicates_call_inner_fifty_times()
    {
        using var rig = Rig.Create();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ChatResponse>[] tasks = Enumerable.Range(0, 50).Select(async _ =>
        {
            await gate.Task;
            return await rig.SendAsync("how do i return an item");
        }).ToArray();
        gate.SetResult();

        ChatResponse[] responses = await Task.WhenAll(tasks);

        Assert.Equal(50, rig.Inner.Calls);
        Assert.Equal(50, responses.Select(r => r.Text).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(1, (await rig.Store.GetStatsAsync(TestContext.Current.CancellationToken)).EntryCount);
        Assert.All(rig.Observer.Outcomes, o => Assert.True(o.Admission is ChatAdmissionResult.Stored or ChatAdmissionResult.Replaced or ChatAdmissionResult.SkippedWouldHit));
        Assert.Equal(50, rig.Observer.Outcomes.Count);
    }

    [Fact]
    public async Task Would_hit_never_stores_fresh_response()
    {
        using var rig = Rig.Create();
        await rig.SendAsync("how do i return an item");
        int stores = rig.Store.StoreCalls;

        await rig.SendAsync("how do i return an item");

        Assert.Equal(stores, rig.Store.StoreCalls);
        Assert.Equal(1.0, rig.Metrics.Sum("semdis.chat.admissions", (ChatTags.AdmissionResult, "skipped_would_hit")));
    }

    [Fact]
    public async Task Embeds_only_after_exact_miss_and_reuses_vector_for_admission()
    {
        using var rig = Rig.Create();
        await rig.SendAsync("how do i return an item");
        Assert.Equal(1, rig.Embedder.Calls);

        await rig.SendAsync("how do i return an item");

        Assert.Equal(1, rig.Embedder.Calls);
    }

    [Theory]
    [InlineData("length")]
    [InlineData("filter")]
    [InlineData("toolcalls")]
    [InlineData("null")]
    [InlineData("empty")]
    [InlineData("nontext")]
    [InlineData("continuation")]
    [InlineData("oversize")]
    [InlineData("stop")]
    public async Task Admission_only_for_clean_complete_misses(string kind)
    {
        using var rig = Rig.Create(o => o.MaxAdmitChars = 50);
        rig.Inner.Respond = _ =>
        {
            var message = new ChatMessage(ChatRole.Assistant, "a fine answer");
            var response = new ChatResponse(message) { FinishReason = ChatFinishReason.Stop };
            switch (kind)
            {
                case "length":
                    response.FinishReason = ChatFinishReason.Length;
                    break;
                case "filter":
                    response.FinishReason = ChatFinishReason.ContentFilter;
                    break;
                case "toolcalls":
                    response.FinishReason = ChatFinishReason.ToolCalls;
                    break;
                case "null":
                    response.FinishReason = null;
                    break;
                case "empty":
                    message.Contents = [new TextContent("   ")];
                    break;
                case "nontext":
                    message.Contents.Add(new FunctionCallContent("1", "f"));
                    break;
                case "continuation":
                    response.ContinuationToken = new TestToken();
                    break;
                case "oversize":
                    message.Contents = [new TextContent(new string('x', 51))];
                    break;
            }

            return response;
        };

        await rig.SendAsync("how do i return an item");

        Assert.Equal(kind == "stop" ? 1 : 0, rig.Store.StoreCalls);
        Assert.Equal(1, rig.Inner.Calls);
    }

    [Fact]
    public async Task Provider_throws_propagates_same_instance_stores_nothing_no_retry()
    {
        using var rig = Rig.Create();
        var failure = new InvalidOperationException("provider down");
        rig.Inner.Throw = failure;

        InvalidOperationException caught = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.SendAsync("how do i return an item"));

        Assert.Same(failure, caught);
        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal(0, rig.Store.StoreCalls);
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(ChatProviderResult.Failed, outcome.ProviderResult);
        Assert.Equal(1.0, rig.Metrics.Sum("semdis.chat.provider.errors"));
    }

    [Fact]
    public async Task Stale_scope_version_rejects_admission()
    {
        using var rig = Rig.Create();

        // The scope is invalidated after the probe read its version and before the provider answered.
        rig.Store.OnFindExact = scope => ((InMemoryStore)rig.Store.Inner).RemoveScope(scope); // the in-memory store: a synchronous hook may call it directly

        await rig.SendAsync("how do i return an item");

        Assert.Equal(ChatAdmissionResult.RejectedStaleScope, rig.Observer.Single.Admission);
        Assert.Equal(0, (await rig.Store.GetStatsAsync(TestContext.Current.CancellationToken)).EntryCount);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S2094:Classes should not be empty", Justification = "Minimal ResponseContinuationToken subclass; the base type needs no members.")]
    private sealed class TestToken : ResponseContinuationToken;
}
