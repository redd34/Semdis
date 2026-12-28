using Microsoft.Extensions.Time.Testing;
using Semdis.Abstractions.Stores;
using Semdis.Extensions.AI.Verification;
using Semdis.Stores;

namespace Semdis.Extensions.AI.Tests;

/// <summary><c>MaxServedAge</c>: a hit that is too old is not served, and the fresh answer takes its place.</summary>
public sealed class ServeAgeTests
{
    private const string Q = "how do i return an item";
    private const string Paraphrase = "return an item how do i";
    private static readonly TimeSpan s_max = TimeSpan.FromHours(6);

    // The store stamps its entries with a clock of its own, as a database does.
    private readonly FakeTimeProvider _storeTime = new(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task An_exact_hit_is_served_up_to_the_limit_and_then_replaced_with_one_provider_call()
    {
        using Rig rig = Serve(o => o.MaxServedAge = s_max);
        await rig.SendAsync(Q);
        Advance(rig, s_max);
        Assert.Equal("answer 1", (await rig.SendAsync(Q)).Text);

        Advance(rig, TimeSpan.FromSeconds(1));
        Assert.Equal("answer 2", (await rig.SendAsync(Q)).Text);

        ChatCacheOutcome refused = rig.Observer.Outcomes[2];
        Assert.Equal((ChatOutcomeKind.HitRejected, "too_old", ChatAdmissionResult.Replaced), (refused.Kind, refused.RejectionCode, refused.Admission));
        Assert.Equal(s_max + TimeSpan.FromSeconds(1), refused.MatchedEntryAge);
        Assert.Equal("answer 2", (await rig.SendAsync(Q)).Text);
        Assert.Equal(ChatOutcomeKind.ServedExact, rig.Observer.Outcomes[3].Kind);
        Assert.Equal(2, rig.Inner.Calls);
    }

    [Fact]
    public async Task A_semantic_hit_past_the_limit_is_not_served_and_the_fresh_answer_is_stored()
    {
        using Rig rig = Serve(o => o.MaxServedAge = s_max);
        await rig.SendAsync(Q);
        Advance(rig, s_max + TimeSpan.FromSeconds(1));

        Assert.Equal("answer 2", (await rig.SendAsync(Paraphrase)).Text);

        ChatCacheOutcome refused = rig.Observer.Outcomes[1];
        Assert.Equal((ChatOutcomeKind.HitRejected, "too_old", ChatAdmissionResult.Stored), (refused.Kind, refused.RejectionCode, refused.Admission));
        Assert.Equal("answer 2", (await rig.SendAsync(Paraphrase)).Text);
        Assert.Equal(ChatOutcomeKind.ServedExact, rig.Observer.Outcomes[2].Kind);
        Assert.Equal(2, rig.Inner.Calls);
    }

    [Fact]
    public async Task An_answer_of_unknown_age_is_served_only_without_a_limit()
    {
        using Rig rig = Serve();
        await rig.SendAsync(Q);

        // A store of the application whose ids do not say when they were made.
        rig.Store.MapSimilar = result => result.Entry is { } entry
            ? CacheLookupResult.SemanticHit(new CacheEntry(Guid.NewGuid(), entry.Scope, entry.Question, entry.Response), result.Similarity)
            : result;
        await rig.SendAsync(Paraphrase);
        Assert.Equal(ChatOutcomeKind.ServedSemantic, rig.Observer.Outcomes[1].Kind);
        Assert.Null(rig.Observer.Outcomes[1].MatchedEntryAge);

        rig.Options.Set(new SemdisChatOptions { Mode = SemdisChatMode.Serve, MaxServedAge = s_max }, rig.Name);
        await rig.SendAsync(Paraphrase);
        Assert.Equal((ChatOutcomeKind.HitRejected, "age_unknown"), (rig.Observer.Outcomes[2].Kind, rig.Observer.Outcomes[2].RejectionCode));
    }

    // The best match being young says nothing about the next one.
    [Fact]
    public async Task A_runner_up_past_the_limit_is_not_served_when_the_young_best_match_is_refused()
    {
        var verifier = new ScriptedVerifier { Script = (hit, _) => new ValueTask<ChatHitVerdict>(hit.CachedQuestion == "young" ? ChatHitVerdict.Reject("not_this_one") : ChatHitVerdict.Accept) };
        using Rig rig = Rig.Serve(
            o =>
            {
                o.MaxServedAge = s_max;
                o.MaxCandidates = 3;
            },
            deps: d => d.Verifier = verifier,
            store: b => b.UseStore(new ClockedStoreFactory(_storeTime)));
        rig.Embedder.FixedVector = [1f, 0f, 0f, 0f, 0f, 0f, 0f, 0f];
        await rig.Store.StoreAsync(rig.ScopeFor(Q), "old", new CachedResponse("old answer"), new float[] { 0.95f, 0.31f, 0f, 0f, 0f, 0f, 0f, 0f }, cancellationToken: TestContext.Current.CancellationToken);
        Advance(rig, s_max);
        await rig.Store.StoreAsync(rig.ScopeFor(Q), "young", new CachedResponse("young answer"), new float[] { 1f, 0f, 0f, 0f, 0f, 0f, 0f, 0f }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("old answer", (await rig.SendAsync(Q)).Text); // just young enough

        Advance(rig, TimeSpan.FromSeconds(1));
        Assert.Equal("answer 1", (await rig.SendAsync(Q)).Text);

        ChatCacheOutcome refused = rig.Observer.Outcomes[1];
        Assert.Equal((ChatOutcomeKind.HitRejected, "not_this_one", ChatAdmissionResult.Stored), (refused.Kind, refused.RejectionCode, refused.Admission));
        Assert.Equal(TimeSpan.FromSeconds(1), refused.MatchedEntryAge); // still the best match
        Assert.Equal(3, verifier.Calls); // the old one was not even checked the second time
    }

    [Fact]
    public async Task Observe_reports_the_age_and_ignores_the_limit()
    {
        using Rig rig = Serve(o =>
        {
            o.Mode = SemdisChatMode.Observe;
            o.MaxServedAge = s_max;
        });
        await rig.SendAsync(Q);
        Assert.Null(rig.Observer.Outcomes[0].MatchedEntryAge);
        Advance(rig, s_max * 2);

        await rig.SendAsync(Q);

        ChatCacheOutcome hit = rig.Observer.Outcomes[1];
        Assert.Equal((ChatOutcomeKind.WouldHitExact, ChatAdmissionResult.SkippedWouldHit), (hit.Kind, hit.Admission));
        Assert.Equal(s_max * 2, hit.MatchedEntryAge);
    }

    private Rig Serve(Action<SemdisChatOptions>? options = null) => Rig.Serve(options, store: b => b.UseStore(new ClockedStoreFactory(_storeTime)));

    private void Advance(Rig rig, TimeSpan by)
    {
        rig.Time.Advance(by);
        _storeTime.Advance(by);
    }

    private sealed class ClockedStoreFactory(TimeProvider time) : SemdisStoreFactoryBase
    {
        public override StoreCapabilities Capabilities => new InMemoryStoreFactory().Capabilities;

        protected override ISemdisStore CreateStore(StoreCreationContext context) => new InMemoryStoreFactory().Create(context with { TimeProvider = time });
    }
}
