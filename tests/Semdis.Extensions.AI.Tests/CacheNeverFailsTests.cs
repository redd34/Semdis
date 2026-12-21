using System.Collections;
using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Runtime;

namespace Semdis.Extensions.AI.Tests;

/// <summary>Replaceable cache-side parts that break their contract never fail a request and never change the provider's answer.</summary>
public sealed class CacheNeverFailsTests
{
    private const string Q = "how do i return an item";

    [Fact]
    public async Task Replay_that_throws_falls_back_to_the_provider_once()
    {
        using var rig = Rig.Serve(deps: d => d.Replay = new BrokenReplay());
        await rig.SendAsync(Q);

        ChatResponse response = await rig.SendAsync(Q);

        Assert.Equal("answer 2", response.Text);
        Assert.Equal(2, rig.Inner.Calls);
        AssertReplayFailed(rig);
    }

    [Fact]
    public async Task Replay_that_returns_no_response_falls_back_to_the_provider_once()
    {
        using var rig = Rig.Serve(deps: d => d.Replay = new BrokenReplay { ReturnNull = true });
        await rig.SendAsync(Q);

        ChatResponse response = await rig.SendAsync(Q);

        Assert.Equal("answer 2", response.Text);
        Assert.Equal(2, rig.Inner.Calls);
        AssertReplayFailed(rig);
    }

    [Fact]
    public async Task Streaming_replay_that_throws_falls_back_to_the_provider_stream_once()
    {
        using var rig = Rig.Serve(deps: d => d.Replay = new BrokenReplay());
        await rig.SendAsync(Q);

        List<ChatResponseUpdate> updates = await rig.StreamAsync(Q);

        Assert.Equal("answer 2", string.Concat(updates.Select(u => u.Text)));
        Assert.Equal(2, rig.Inner.Calls);
        AssertReplayFailed(rig);
    }

    [Fact]
    public async Task Streaming_replay_that_fails_part_way_delivers_nothing_twice()
    {
        // The updates are built in full before the first one is yielded, so a list that fails while it is read is a failure before any content.
        using var rig = Rig.Serve(deps: d => d.Replay = new BrokenReplay { FailAfter = 1 });
        await rig.SendAsync(Q);

        List<ChatResponseUpdate> updates = await rig.StreamAsync(Q);

        Assert.Equal("answer 2", string.Concat(updates.Select(u => u.Text)));
        Assert.DoesNotContain(updates, u => u.AdditionalProperties?.ContainsKey("semdis.served") == true);
        Assert.Equal(2, rig.Inner.Calls);
        AssertReplayFailed(rig);
    }

    [Fact]
    public async Task Malformed_provider_response_is_returned_unchanged_and_only_admission_fails()
    {
        using var rig = Rig.Create();
        var malformed = new ChatResponse([null!]) { FinishReason = ChatFinishReason.Stop };
        rig.Inner.Respond = _ => malformed;

        ChatResponse response = await rig.SendAsync(Q);

        Assert.Same(malformed, response);
        Assert.Equal(1, rig.Inner.Calls);
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(ChatProviderResult.Succeeded, outcome.ProviderResult);
        Assert.Equal(ChatAdmissionResult.Failed, outcome.Admission);
        Assert.Equal("admission", outcome.FallbackStage);
        Assert.Equal("error", outcome.FallbackReason);
        Assert.Equal(0, rig.Store.StoreCalls);
    }

    [Fact]
    public async Task Answer_text_that_throws_while_it_is_admitted_never_fails_the_call()
    {
        using var rig = Rig.Create();
        var runtime = new ChatRuntime(rig.Inner, rig.Cache, new SemdisChatDependenciesBuilder(rig).Create());
        using (runtime)
        {
            PreparedChatRequest prepared = runtime.Prepare([.. Rig.Ask(Q)], Rig.Opts(), streaming: false, runtime.Settings);
            var session = new ObserveSession(runtime, prepared, TestContext.Current.CancellationToken);
            session.StartProbe();
            Assert.Equal(ChatOutcomeKind.WouldMiss, (await session.AwaitProbeAsync())!.Kind);

            await session.AdmitAsync(new ChatAdmissionCandidate(ChatFinishReason.Stop, false, false, false, 6, false, true), () => throw new InvalidOperationException("text bug"));
            session.Emit();

            Assert.Equal(ChatAdmissionResult.Failed, rig.Observer.Single.Admission);
            Assert.Equal("admission", rig.Observer.Single.FallbackStage);
            Assert.Equal(0, rig.Store.StoreCalls);
        }
    }

    [Theory]
    [InlineData(SemdisChatMode.Observe, "throws")]
    [InlineData(SemdisChatMode.Observe, "faulted")]
    [InlineData(SemdisChatMode.Observe, "null")]
    [InlineData(SemdisChatMode.Serve, "throws")]
    [InlineData(SemdisChatMode.Serve, "faulted")]
    [InlineData(SemdisChatMode.Serve, "null")]
    public async Task Probe_runner_that_breaks_its_contract_never_fails_the_call(SemdisChatMode mode, string how)
    {
        using var rig = Rig.Create(o => o.Mode = mode, deps: d => d.ProbeRunner = new BrokenRunner(how));

        ChatResponse response = await rig.SendAsync(Q);

        Assert.Equal("answer 1", response.Text);
        Assert.Equal(1, rig.Inner.Calls);
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(ChatOutcomeKind.CacheUnavailable, outcome.Kind);
        Assert.Equal("probe", outcome.FallbackStage);
        Assert.Equal("error", outcome.FallbackReason);
        Assert.Equal(1, rig.Metrics.Sum("semdis.chat.fallbacks", ("semdis.stage", "probe"), ("semdis.reason", "error")));
    }

    private static void AssertReplayFailed(Rig rig)
    {
        ChatCacheOutcome outcome = rig.Observer.Outcomes[^1];
        Assert.Equal(ChatOutcomeKind.HitRejected, outcome.Kind);
        Assert.Equal("replay_error", outcome.RejectionCode);
        Assert.Equal("replay", outcome.FallbackStage);
        Assert.Equal("error", outcome.FallbackReason);
        Assert.Equal(ChatProviderResult.Succeeded, outcome.ProviderResult);
        Assert.Equal(1, rig.Metrics.Sum("semdis.chat.fallbacks", ("semdis.stage", "replay")));
    }

    private sealed class BrokenReplay : IChatReplayFactory
    {
        public bool ReturnNull { get; init; }

        public int? FailAfter { get; init; }

        public ChatResponse CreateResponse(ChatServedAnswer answer) => ReturnNull ? null! : throw new InvalidOperationException("replay bug");

        public IReadOnlyList<ChatResponseUpdate> CreateUpdates(ChatServedAnswer answer, int chunkChars) =>
            FailAfter is { } n ? new FailingList(ChatReplayFactory.Instance.CreateUpdates(answer, 1), n) : throw new InvalidOperationException("replay bug");
    }

    private sealed class FailingList(IReadOnlyList<ChatResponseUpdate> inner, int failAfter) : IReadOnlyList<ChatResponseUpdate>
    {
        public int Count => inner.Count;

        public ChatResponseUpdate this[int index] => index < failAfter ? inner[index] : throw new InvalidOperationException("replay bug");

        public IEnumerator<ChatResponseUpdate> GetEnumerator()
        {
            for (int i = 0; i < inner.Count; i++)
            {
                yield return this[i];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class BrokenRunner(string how) : IChatProbeRunner
    {
        public Task<ChatProbe> RunAsync(IChatRuntime rt, PreparedChatRequest p, CancellationToken probeToken, CancellationToken callerToken, bool yieldFirst = false) => how switch
        {
            "throws" => throw new InvalidOperationException("runner bug"),
            "faulted" => Task.FromException<ChatProbe>(new InvalidOperationException("runner bug")),
            _ => Task.FromResult<ChatProbe>(null!),
        };
    }
}
