using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Verification;

namespace Semdis.Extensions.AI.Tests;

/// <summary><c>MaxCandidates</c>: when a semantic match is refused, the next best one may be served, after the same checks and in the same time.</summary>
public sealed class ServeCandidatesTests
{
    private const string Q = "a plan for 5 users";
    private static readonly float[] s_query = [1f, 0f, 0f, 0f, 0f, 0f, 0f, 0f];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_runner_up_is_served_when_the_best_match_is_refused(bool streaming)
    {
        using Rig rig = Serve(3, new NumberAndNegationVerifier());
        await StoreAsync(rig, "the plan for 50 users", "fifty", 0.99f);
        CacheEntry right = await StoreAsync(rig, "which plan for five users", "five", 0.95f);

        string text = streaming ? string.Concat(await rig.StreamAsync(Q)) : (await rig.SendAsync(Q)).Text;

        Assert.Equal("five", text);
        Assert.Equal(0, rig.Inner.Calls);
        ChatCacheOutcome served = Assert.Single(rig.Observer.Outcomes);
        Assert.Equal((ChatOutcomeKind.ServedSemantic, right.Id), (served.Kind, served.MatchedEntryId));
        Assert.Equal(0.95f, served.Similarity!.Value, 0.001f);
        Assert.Null(served.RejectionCode);
    }

    [Fact]
    public async Task By_default_only_the_best_match_counts_and_the_store_call_is_the_plain_one()
    {
        using Rig rig = Serve(null, new NumberAndNegationVerifier());
        await StoreAsync(rig, "the plan for 50 users", "fifty", 0.99f);
        await StoreAsync(rig, "which plan for five users", "five", 0.95f);

        Assert.Equal("answer 1", (await rig.SendAsync(Q)).Text);

        Assert.Equal("numbers_differ", rig.Observer.Outcomes[0].RejectionCode);
        Assert.Equal(1, rig.Store.SimilarCalls);
        Assert.Empty(rig.Store.CandidateCalls);
    }

    // Without an entry of its own the question would pay for a verifier call and a provider call every time.
    [Fact]
    public async Task The_fresh_answer_is_stored_after_a_semantic_refusal_and_served_next_time()
    {
        using Rig rig = Serve(3, ScriptedVerifier.Rejecting("wrong"));
        await StoreAsync(rig, "best", "best answer", 0.99f);
        await StoreAsync(rig, "next", "next answer", 0.95f);

        await rig.SendAsync(Q);

        ChatCacheOutcome refused = rig.Observer.Outcomes[0];
        Assert.Equal((ChatOutcomeKind.HitRejected, "wrong", ChatAdmissionResult.Stored), (refused.Kind, refused.RejectionCode, refused.Admission));
        Assert.Equal(0.99f, refused.Similarity!.Value, 0.001f); // the best match, not the last one tried
        CacheLookupResult stored = await rig.Store.FindExactAsync(rig.ScopeFor(Q), Q, TestContext.Current.CancellationToken);
        Assert.Equal("answer 1", stored.Entry?.Response.Text);
    }

    [Fact]
    public async Task A_verifier_that_times_out_is_not_asked_again_and_nothing_is_stored()
    {
        ScriptedVerifier verifier = ScriptedVerifier.Hanging(honorToken: false);
        using Rig rig = Serve(3, verifier);
        await StoreAsync(rig, "best", "best answer", 0.99f);
        await StoreAsync(rig, "next", "next answer", 0.95f);
        int stored = rig.Store.StoreCalls;

        Task<ChatResponse> request = rig.SendAsync(Q);
        await WaitForCallsAsync(verifier, 1);
        rig.Time.Advance(TimeSpan.FromMilliseconds(101));

        Assert.Equal("answer 1", (await request).Text);
        Assert.Equal(1, verifier.Calls);
        Assert.Equal(("verifier_timeout", ChatAdmissionResult.SkippedWouldHit), (rig.Observer.Outcomes[0].RejectionCode, rig.Observer.Outcomes[0].Admission));
        Assert.Equal(stored, rig.Store.StoreCalls);
    }

    [Fact]
    public async Task All_checks_of_a_request_share_one_deadline()
    {
        Rig? running = null;
        var verifier = new ScriptedVerifier();
        verifier.Script = async (_, _) =>
        {
            if (verifier.Calls == 1)
            {
                running!.Time.Advance(TimeSpan.FromMilliseconds(60));
                return ChatHitVerdict.Reject("wrong");
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, CancellationToken.None);
            return ChatHitVerdict.Accept;
        };
        using Rig rig = running = Serve(3, verifier);
        await StoreAsync(rig, "best", "best answer", 0.99f);
        await StoreAsync(rig, "next", "next answer", 0.95f);

        Task<ChatResponse> request = rig.SendAsync(Q);
        await WaitForCallsAsync(verifier, 2);
        rig.Time.Advance(TimeSpan.FromMilliseconds(41));

        Assert.Equal("answer 1", (await request.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Text);
        Assert.Equal("wrong", rig.Observer.Outcomes[0].RejectionCode); // the decision about the best match stands
        Assert.Equal(1, rig.Metrics.Sum("semdis.chat.fallbacks", ("semdis.stage", "verifier")));
    }

    [Fact]
    public async Task Candidates_never_come_from_another_tenant()
    {
        var seen = new List<string>();
        var verifier = new ScriptedVerifier
        {
            Script = (hit, _) =>
            {
                seen.Add(hit.CachedQuestion);
                return new ValueTask<ChatHitVerdict>(ChatHitVerdict.Reject());
            },
        };
        using Rig rig = Serve(8, verifier);
        await StoreAsync(rig, "theirs", "their answer", 1f, "tenant-B");
        await StoreAsync(rig, "ours", "our answer", 0.95f);

        Assert.Equal("answer 1", (await rig.SendAsync(Q)).Text);

        Assert.Equal(["ours"], seen);
    }

    [Theory]
    [InlineData("a plan for 5 users", "a plan for 50 users", "numbers_differ")]
    [InlineData("a plan for two users", "a plan for 2 users", null)]
    [InlineData("a plan for thirteen users", "a plan for fourteen users", "numbers_differ")]
    [InlineData("a loan of 5 million", "a loan of 5 billion", "numbers_differ")]
    [InlineData("from 5 to 10", "from 10 to 5", "numbers_differ")]
    [InlineData("is it -5 outside", "is it 5 outside", "numbers_differ")]
    [InlineData("is it -5 outside", "is it \u22125 outside", null)]
    [InlineData("take .5 mg", "take 5 mg", "numbers_differ")]
    [InlineData("wait...5 minutes", "wait 5 minutes", null)]
    [InlineData("a change of -$5", "a change of $5", "numbers_differ")]
    [InlineData("from $5-$10", "from $5 to $10", null)]
    [InlineData("what is new in gpt-4", "what is new in gpt 4", null)]
    [InlineData("what is new in v1.2", "what is new in v1.3", "numbers_differ")]
    [InlineData("can I return it", "can I not return it", "negation_differs")]
    [InlineData("why can't I return it", "why can\u2019t I return it", null)]
    [InlineData("why does it work", "why DOESN'T it work", "negation_differs")]
    [InlineData("why does it work", "why doesnt it work", "negation_differs")]
    [InlineData("one more second please", "a bit more time please", null)]
    public async Task Numbers_and_negation_must_agree(string question, string cached, string? code)
    {
        ScriptedVerifier next = ScriptedVerifier.Accepting();
        using Rig rig = Serve(null, new NumberAndNegationVerifier { Next = next });
        await StoreAsync(rig, cached, "cached answer", 0.99f);

        await rig.SendAsync(question);

        Assert.Equal(code, rig.Observer.Outcomes[0].RejectionCode);
        Assert.Equal(code is null ? 1 : 0, next.Calls);
    }

    private static Rig Serve(int? candidates, IChatHitVerifier verifier)
    {
        Rig rig = Rig.Serve(o => o.MaxCandidates = candidates ?? o.MaxCandidates, deps: d => d.Verifier = verifier);
        rig.Embedder.FixedVector = s_query;
        return rig;
    }

    // Stored in the scope of the requests, with the given similarity to them.
    private static async Task<CacheEntry> StoreAsync(Rig rig, string question, string answer, float similarity, string tenant = "tenant-A") =>
        await rig.Store.StoreAsync(
            rig.ScopeFor(question, tenant: tenant), question, new CachedResponse(answer), new[] { similarity, MathF.Sqrt(1f - (similarity * similarity)), 0f, 0f, 0f, 0f, 0f, 0f }, cancellationToken: TestContext.Current.CancellationToken);

    private static async Task WaitForCallsAsync(ScriptedVerifier verifier, int calls)
    {
        for (int i = 0; i < 1000 && verifier.Calls < calls; i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.Equal(calls, verifier.Calls);
    }
}
