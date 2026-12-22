namespace Semdis.Extensions.AI.Tests;

/// <summary>Observers can read which cached question a hit matched, so the pairs can be judged by hand.</summary>
public sealed class MatchedQuestionTests
{
    private const string Cached = "how do i return an item";
    private const string Paraphrase = "return an item how do i";

    [Theory]
    [InlineData(SemdisChatMode.Observe, false, false, ChatOutcomeKind.WouldHitSemantic)]
    [InlineData(SemdisChatMode.Observe, true, false, ChatOutcomeKind.WouldHitSemantic)]
    [InlineData(SemdisChatMode.Serve, false, false, ChatOutcomeKind.ServedSemantic)]
    [InlineData(SemdisChatMode.Serve, true, false, ChatOutcomeKind.ServedSemantic)]
    [InlineData(SemdisChatMode.Serve, false, true, ChatOutcomeKind.HitRejected)]
    [InlineData(SemdisChatMode.Serve, true, true, ChatOutcomeKind.HitRejected)]
    public async Task A_hit_reports_the_cached_question_it_matched_cut_to_the_capture_limit(SemdisChatMode mode, bool streaming, bool reject, ChatOutcomeKind kind)
    {
        using var rig = Rig.Create(
            o =>
            {
                o.Mode = mode;
                o.CaptureText = true;
                o.MaxCapturedChars = 12;
            },
            deps: d => d.Verifier = reject ? ScriptedVerifier.Rejecting() : null);
        await rig.SendAsync(Cached);

        if (streaming)
        {
            await rig.StreamAsync(Paraphrase);
        }
        else
        {
            await rig.SendAsync(Paraphrase);
        }

        Assert.Null(rig.Observer.Outcomes[0].MatchedQuestion); // a miss matched nothing
        ChatCacheOutcome hit = rig.Observer.Outcomes[1];
        Assert.Equal(kind, hit.Kind);
        Assert.Equal(Cached[..12], hit.MatchedQuestion);
        Assert.Equal(Paraphrase[..12], hit.Question);
    }

    [Fact]
    public async Task The_cached_question_is_not_reported_without_CaptureText()
    {
        using var rig = Rig.Create();
        await rig.SendAsync(Cached);

        await rig.SendAsync(Paraphrase);

        Assert.Equal(ChatOutcomeKind.WouldHitSemantic, rig.Observer.Outcomes[1].Kind);
        Assert.Null(rig.Observer.Outcomes[1].MatchedQuestion);
    }
}
