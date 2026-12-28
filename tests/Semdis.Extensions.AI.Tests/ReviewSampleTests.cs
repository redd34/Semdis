using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

/// <summary><c>CaptureReviewSamples</c>: a would-be semantic hit hands both questions and both answers to the observers, so that it can be checked.</summary>
public sealed class ReviewSampleTests
{
    private const string Cached = "how do i return an item";
    private const string Paraphrase = "return an item how do i";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_semantic_would_hit_carries_both_questions_and_both_answers(bool streaming)
    {
        using Rig rig = Rig.Create(o => o.CaptureReviewSamples = true);
        await rig.SendAsync(Cached);
        Assert.Null(rig.Observer.Outcomes[0].Review); // a miss
        string fresh = streaming ? string.Concat(await rig.StreamAsync(Paraphrase)) : (await rig.SendAsync(Paraphrase)).Text;

        ChatCacheOutcome hit = rig.Observer.Outcomes[1];
        Assert.Equal(new ChatReviewSample(Paraphrase, Cached, fresh, "answer 1", hit.Similarity!.Value), hit.Review);
        Assert.Equal(ChatAdmissionResult.SkippedWouldHit, hit.Admission); // looking at the answer does not store it

        await rig.SendAsync(Cached);
        Assert.Equal(ChatOutcomeKind.WouldHitExact, rig.Observer.Outcomes[2].Kind);
        Assert.Null(rig.Observer.Outcomes[2].Review); // an exact hit does not depend on the threshold
    }

    [Fact]
    public async Task Every_text_of_a_sample_is_cut_to_the_capture_limit()
    {
        using Rig rig = Rig.Create(o =>
        {
            o.CaptureReviewSamples = true;
            o.MaxCapturedChars = 6;
        });
        await rig.SendAsync(Cached);

        await rig.SendAsync(Paraphrase);

        ChatReviewSample sample = rig.Observer.Outcomes[1].Review!;
        Assert.Equal(("return", "how do", "answer", "answer"), (sample.Question, sample.MatchedQuestion, sample.Answer, sample.MatchedAnswer));
    }

    [Theory]
    [InlineData(false, SemdisChatMode.Observe)]
    [InlineData(true, SemdisChatMode.Serve)]
    public async Task There_is_no_sample_by_default_or_in_Serve_mode(bool capture, SemdisChatMode mode)
    {
        using Rig rig = Rig.Create(
            o =>
            {
                o.CaptureReviewSamples = capture;
                o.Mode = mode;
                o.CaptureText = true; // another option, which must not turn this one on
            },
            deps: d => d.Verifier = ScriptedVerifier.Throwing(new InvalidOperationException()));
        await rig.SendAsync(Cached);

        await rig.SendAsync(Paraphrase);

        Assert.Equal(ChatAdmissionResult.SkippedWouldHit, rig.Observer.Outcomes[1].Admission);
        Assert.Null(rig.Observer.Outcomes[1].Review);
    }

    [Fact]
    public async Task An_unfinished_answer_gives_no_sample_and_still_reaches_the_caller()
    {
        using Rig rig = Rig.Create(o => o.CaptureReviewSamples = true);
        await rig.SendAsync(Cached);
        rig.Inner.FinishReason = ChatFinishReason.Length;

        Assert.Equal("answer 2", (await rig.SendAsync(Paraphrase)).Text);

        Assert.Equal(ChatOutcomeKind.WouldHitSemantic, rig.Observer.Outcomes[1].Kind);
        Assert.Null(rig.Observer.Outcomes[1].Review);
    }
}
