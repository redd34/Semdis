using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Verification;

namespace Semdis.Extensions.AI.Tests;

/// <summary>With a question selector, only the question is matched and every other character of the user message separates entries.</summary>
public sealed class QuestionSelectorTests
{
    private const string Marker = "Question: ";
    private const string Refunds = "Context: refunds are paid within thirty days by the store that sold the item.\n" + Marker;
    private const string Shipping = "Context: parcels are sent within two days by the store that sold the item.\n" + Marker;

    // Same length and first letters, so the fake embedder gives both the same vector although the letters differ.
    private const string Asked = "how long do refunds take";
    private const string Reworded = "how long do rebates take";

    private static Range? AfterMarker(string text)
    {
        int at = text.LastIndexOf(Marker, StringComparison.Ordinal);
        return at < 0 ? null : (at + Marker.Length)..;
    }

    private static Rig Serve(Func<string, Range?>? selector, Action<SemdisChatOptions>? options = null, bool opaque = false, Action<SemdisChatDependenciesBuilder>? deps = null) =>
        Rig.Create(
            o =>
            {
                o.Mode = SemdisChatMode.Serve;
                options?.Invoke(o);
            },
            opaque: opaque,
            builder: selector is null ? null : b => b.UseQuestionSelector(selector),
            deps: deps);

    // The problem: shared context makes different questions look alike.
    [Theory]
    [InlineData(false, "answer 1")]
    [InlineData(true, "answer 2")]
    public async Task Shared_context_does_not_make_different_questions_match(bool select, string expected)
    {
        using Rig rig = Serve(select ? AfterMarker : null);

        await rig.SendAsync(Refunds + "who pays");
        ChatResponse other = await rig.SendAsync(Refunds + "reason");

        Assert.Equal(expected, other.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reworded_question_with_the_same_context_is_served(bool opaque)
    {
        using Rig rig = Serve(AfterMarker, opaque: opaque);

        await rig.SendAsync(Refunds + Asked);
        ChatResponse second = await rig.SendAsync(Refunds + Reworded);

        Assert.Equal("answer 1", second.Text);
        Assert.Equal(ChatOutcomeKind.ServedSemantic, rig.Observer.Outcomes[1].Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Same_question_with_another_context_is_never_served(bool opaque)
    {
        using Rig rig = Serve(AfterMarker, opaque: opaque);

        await rig.SendAsync(Refunds + Asked);
        ChatResponse other = await rig.SendAsync(Shipping + Asked);

        Assert.Equal("answer 2", other.Text);
    }

    // Each pair holds the same question; what differs is the text before it, after it, or on which side of it the text stands.
    [Theory]
    [InlineData("a [q] b", "a [q] c")]
    [InlineData("a [q] b", "c [q] b")]
    [InlineData("a[q]", "[q]a")]
    [InlineData("ab[q]c", "a[q]bc")]
    [InlineData("[q]", "[q] ")]
    public async Task Any_difference_around_the_question_separates_entries(string first, string second)
    {
        using Rig rig = Serve(text => text.IndexOf('[', StringComparison.Ordinal)..(text.IndexOf(']', StringComparison.Ordinal) + 1));

        await rig.SendAsync(first);
        await rig.SendAsync(second);
        await rig.SendAsync(second);

        Assert.Equal(2, rig.Inner.Calls);
        Assert.Equal(ChatOutcomeKind.ServedExact, rig.Observer.Outcomes[2].Kind);
    }

    [Fact]
    public async Task Custom_fingerprinter_that_ignores_the_context_still_isolates_it()
    {
        using Rig rig = Serve(AfterMarker, deps: d => d.Fingerprinter = new ConstantFingerprinter());

        await rig.SendAsync(Refunds + Asked);
        await rig.SendAsync(Shipping + Asked);

        Assert.Equal(2, rig.Inner.Calls);
        Assert.All(rig.Observer.Outcomes, o => Assert.Equal(ChatOutcomeKind.WouldMiss, o.Kind));
    }

    // Entries stored before the selector was set hold whole prompts, so they must not answer a plain question.
    [Fact]
    public async Task Entry_stored_without_a_selector_is_not_matched_with_one()
    {
        Assert.NotEqual(await ContextOf(null), await ContextOf(_ => Range.All));

        static async Task<string?> ContextOf(Func<string, Range?>? selector)
        {
            using Rig rig = Serve(selector);
            string? context = null;
            rig.Store.OnFindExact = scope => context = scope.RequestContext;
            await rig.SendAsync(Asked);
            return context;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Provider_still_gets_the_whole_message(bool streaming)
    {
        using Rig rig = Serve(AfterMarker);

        if (streaming)
        {
            await rig.StreamAsync(Refunds + Asked);
        }
        else
        {
            await rig.SendAsync(Refunds + Asked);
        }

        Assert.Equal(Refunds + Asked, Assert.Single(rig.Inner.LastMessages!).Text);
    }

    // The length limits are about the text that is matched, so a long context no longer rules a request out.
    [Fact]
    public async Task Length_limits_apply_to_the_selected_question()
    {
        using Rig rig = Serve(AfterMarker, o => o.MaxQuestionChars = o.MaxSemanticQuestionChars = Asked.Length);

        await rig.SendAsync(Refunds + Asked);
        ChatResponse second = await rig.SendAsync(Refunds + Reworded);

        Assert.Equal("answer 1", second.Text);
    }

    [Fact]
    public async Task Message_the_selector_does_not_recognise_bypasses_and_the_warning_says_why()
    {
        using Rig rig = Serve(AfterMarker);

        await rig.SendAsync("no marker here");
        await rig.SendAsync("no marker here");

        Assert.Equal(2, rig.Inner.Calls);
        Assert.All(rig.Observer.Outcomes, o => Assert.Equal(BypassReason.QuestionNotSelected, o.BypassReason));
        Assert.Contains("UseQuestionSelector", Assert.Single(rig.Logs.GetSnapshot(), r => r.Id.Id == 2017).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Selector_that_throws_or_points_outside_the_text_bypasses(bool throws)
    {
        using Rig rig = Serve(text => throws ? throw new FormatException("boom") : ..(text.Length + 1));

        ChatResponse response = await rig.SendAsync(Asked);

        Assert.Equal("answer 1", response.Text);
        Assert.Equal(BypassReason.EligibilityError, Assert.Single(rig.Observer.Outcomes).BypassReason);
    }

    // A selector written for single-turn prompts may well fail on a request that bypasses anyway: the reason that explains the request wins.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rule_that_bypasses_the_request_is_reported_before_a_selector_problem(bool throws)
    {
        using Rig rig = Serve(_ => throws ? throw new FormatException("boom") : null);

        await rig.Client.GetResponseAsync(
            [new ChatMessage(ChatRole.User, Asked), new ChatMessage(ChatRole.Assistant, "30 days"), new ChatMessage(ChatRole.User, "thanks")],
            Rig.Opts(),
            TestContext.Current.CancellationToken);

        ChatCacheOutcome outcome = Assert.Single(rig.Observer.Outcomes);
        Assert.Equal(BypassReason.MultiTurn, outcome.BypassReason);
        Assert.Null(outcome.FallbackStage);
    }

    [Fact]
    public async Task Blank_selection_bypasses()
    {
        using Rig rig = Serve(_ => ..0);

        await rig.SendAsync(Asked);

        Assert.Equal(BypassReason.EmptyQuestion, Assert.Single(rig.Observer.Outcomes).BypassReason);
    }

    // The surrounding text may be private: it is never captured, and the resolver and the verifier see the same question as the cache.
    [Fact]
    public async Task Captured_text_and_the_verifier_see_only_the_selected_question()
    {
        var verifier = new ScriptedVerifier();
        string? resolved = null;
        using Rig rig = Serve(AfterMarker, o => o.CaptureText = true, deps: d => d.Verifier = verifier);
        rig.Resolver.Resolve = (request, _) =>
        {
            resolved = request.Question;
            return ValueTask.FromResult(ChatScopeResolution.Resolved("tenant", "auth", "rev"));
        };

        await rig.SendAsync(Refunds + Asked);
        await rig.SendAsync(Refunds + Reworded);

        Assert.Equal((Reworded, Asked), (rig.Observer.Outcomes[1].Question, rig.Observer.Outcomes[1].MatchedQuestion));
        ChatHitCandidate candidate = Assert.NotNull(verifier.Last);
        Assert.Equal((Reworded, Reworded), (candidate.Request.Question, resolved));
        Assert.Equal(Refunds + Reworded, Assert.Single(candidate.Request.Messages).Text);
    }

    [Fact]
    public void Later_builder_wins_and_an_earlier_selector_is_kept()
    {
        var earlier = new SemdisChatBuilder("faq");
        earlier.UseQuestionSelector(_ => null).UseSingleTenantScope("public", "kb-1");

        Assert.Null(earlier.Merge(new SemdisChatBuilder("faq")).Build(null, null, []).QuestionSelector!("x"));
        Assert.Equal(Range.All, earlier.Merge(new SemdisChatBuilder("faq").UseQuestionSelector(_ => Range.All)).Build(null, null, []).QuestionSelector!("x"));
    }

    private sealed class ConstantFingerprinter : IChatRequestFingerprinter
    {
        public int Version => 1;

        public bool TryCompute(ChatRequestView request, Semdis.Abstractions.Embeddings.EmbedderIdentity embedder, out ChatFingerprint fingerprint)
        {
            fingerprint = new ChatFingerprint(Version, "constant");
            return true;
        }
    }
}
