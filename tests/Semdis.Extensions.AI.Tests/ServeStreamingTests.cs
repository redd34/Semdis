using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Runtime;

namespace Semdis.Extensions.AI.Tests;

public sealed class ServeStreamingTests
{
    private const string Q = "how do i return an item";

    [Fact]
    public async Task Cached_answer_is_replayed_as_chunked_updates_without_calling_the_provider()
    {
        using var rig = Rig.Serve(o => o.ReplayChunkChars = 4);
        await rig.SendAsync(Q); // "answer 1" is admitted by a non-streaming miss

        List<ChatResponseUpdate> updates = await rig.StreamAsync(Q);

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal(["answ", "er 1"], updates.Select(u => u.Text));
        Assert.Equal(ChatRole.Assistant, updates[0].Role);
        Assert.True((bool)updates[0].AdditionalProperties!["semdis.served"]!);
        Assert.Null(updates[0].FinishReason);
        Assert.Equal(ChatFinishReason.Stop, updates[^1].FinishReason);
        ChatCacheOutcome outcome = rig.Observer.Outcomes[1];
        Assert.Equal(ChatOutcomeKind.ServedExact, outcome.Kind);
        Assert.True(outcome.Streaming);
        Assert.Equal(ChatProviderResult.NotCalled, outcome.ProviderResult);
    }

    [Fact]
    public async Task Replayed_updates_round_trip_into_the_cached_response()
    {
        using var rig = Rig.Serve();
        await rig.SendAsync(Q);
        List<ChatResponseUpdate> updates = await rig.StreamAsync(Q);

        ChatResponse response = updates.ToChatResponse();

        Assert.Equal("answer 1", response.Text);
        Assert.Equal(ChatFinishReason.Stop, response.FinishReason);
        Assert.Equal("exact", response.AdditionalProperties!["semdis.served.match"]);
    }

    [Fact]
    public void Replay_never_splits_a_surrogate_pair()
    {
        string text = "a\U0001F600\U0001F600b"; // a, two emoji (two chars each), b
        IReadOnlyList<ChatResponseUpdate> updates = ChatReplayFactory.Instance.CreateUpdates(new ChatServedAnswer(text, CacheMatchKind.Exact, 1f), chunkChars: 2);

        Assert.Equal(text, string.Concat(updates.Select(u => u.Text)));
        Assert.All(updates, u => Assert.False(char.IsHighSurrogate(u.Text[^1]), "an update ends in the middle of a surrogate pair"));
    }

    [Fact]
    public async Task Streaming_miss_streams_from_the_provider_and_admits_a_clean_stream()
    {
        using var rig = Rig.Serve();

        List<ChatResponseUpdate> first = await rig.StreamAsync(Q);

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal("answer 1", string.Concat(first.Select(u => u.Text)));
        Assert.Equal(ChatAdmissionResult.Stored, rig.Observer.Single.Admission);
        Assert.Contains("semdis:serve", (await rig.Store.Inner.FindExactAsync(rig.ScopeFor(Q), Q, TestContext.Current.CancellationToken)).Entry!.Tags);

        List<ChatResponseUpdate> second = await rig.StreamAsync(Q);
        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal("answer 1", string.Concat(second.Select(u => u.Text)));
    }

    [Fact]
    public async Task Failed_stream_is_never_stored()
    {
        using var rig = Rig.Serve();
        rig.Inner.Throw = new InvalidOperationException("stream broke");

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.StreamAsync(Q));

        Assert.Equal(0, rig.Store.StoreCalls);
        Assert.Equal(ChatProviderResult.Failed, rig.Observer.Single.ProviderResult);
    }

    [Fact]
    public async Task Cancelled_stream_is_never_stored()
    {
        using var rig = Rig.Serve();
        using var cts = new CancellationTokenSource();
        rig.Inner.AfterUpdate = (_, _) => cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.StreamAsync(Q, cancellationToken: cts.Token));

        Assert.Equal(0, rig.Store.StoreCalls);
    }

    [Fact]
    public async Task Early_break_is_never_stored()
    {
        using var rig = Rig.Serve();
        await using (IAsyncEnumerator<ChatResponseUpdate> enumerator = rig.Client.GetStreamingResponseAsync(Rig.Ask(Q), Rig.Opts(), TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken))
        {
            Assert.True(await enumerator.MoveNextAsync());
        }

        Assert.Equal(0, rig.Store.StoreCalls);
        Assert.Equal(ChatProviderResult.Abandoned, rig.Observer.Single.ProviderResult);
    }

    [Theory]
    [InlineData("length")]
    [InlineData("missing")]
    [InlineData("oversize")]
    public async Task Truncated_or_unfinished_stream_is_never_stored(string kind)
    {
        using var rig = Rig.Serve(o => o.MaxStreamBufferChars = 10);
        rig.Inner.Updates = _ => kind switch
        {
            "length" => [new ChatResponseUpdate(ChatRole.Assistant, "ok") { FinishReason = ChatFinishReason.Length }],
            "missing" => [new ChatResponseUpdate(ChatRole.Assistant, "ok")],
            _ => [new ChatResponseUpdate(ChatRole.Assistant, new string('x', 11)) { FinishReason = ChatFinishReason.Stop }],
        };

        List<ChatResponseUpdate> received = await rig.StreamAsync(Q);

        Assert.Single(received);
        Assert.Equal(0, rig.Store.StoreCalls);
    }

    [Fact]
    public async Task Streaming_disabled_bypasses_in_serve_mode_too()
    {
        using var rig = Rig.Serve(o => o.ObserveStreaming = false);
        await rig.SendAsync(Q);

        List<ChatResponseUpdate> updates = await rig.StreamAsync(Q);

        Assert.Equal(2, rig.Inner.Calls);
        Assert.Equal("answer 2", string.Concat(updates.Select(u => u.Text)));
        Assert.Equal(ChatOutcomeKind.Bypassed, rig.Observer.Outcomes[1].Kind);
    }
}
