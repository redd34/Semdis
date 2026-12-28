using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

/// <summary>The tokens of an answer are saved with it, so a hit can say what it saved.</summary>
public sealed class SavedTokensTests
{
    private const string Q = "how do i return an item";
    private const string Saved = "semdis.chat.saved.tokens";

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)] // the sources of the application make a new response, which must keep the tokens
    public async Task A_served_answer_reports_and_counts_the_tokens_it_cost(bool streaming, bool sources)
    {
        using Rig rig = sources
            ? Rig.Serve(builder: b => b.UseSourceProvider((_, _) => new([new CachedSource("doc")])), cache: o => o.Sources.Save = SemdisSourceContent.Ids)
            : Rig.Serve();
        rig.Inner.Respond = _ => Response(100, 40);
        rig.Inner.Updates = _ => Response(100, 40).ToChatResponseUpdates();
        await AskAsync(Q);
        Assert.Null(rig.Observer.Outcomes[0].MatchedUsage);
        Assert.Empty(rig.Metrics.Of(Saved));

        Assert.Null(await AskAsync(Q)); // the hit itself reports no usage: middleware above would count the tokens as spent again
        await AskAsync("return an item how do i");

        Assert.Equal(1, rig.Inner.Calls);
        Assert.All(rig.Observer.Outcomes.Skip(1), hit => Assert.Equal(new TokenUsage { InputTokens = 100, OutputTokens = 40 }, hit.MatchedUsage));
        foreach (string match in new[] { "exact", "semantic" })
        {
            Assert.Equal(100, rig.Metrics.Sum(Saved, (ChatTags.TokenType, "input"), (ChatTags.Match, match)));
            Assert.Equal(40, rig.Metrics.Sum(Saved, (ChatTags.TokenType, "output"), (ChatTags.Match, match)));
        }

        async Task<UsageDetails?> AskAsync(string question) =>
            (streaming ? (await rig.StreamAsync(question)).ToChatResponse() : await rig.SendAsync(question)).Usage;
    }

    [Fact]
    public async Task Observe_shows_what_serving_would_save_and_counts_nothing()
    {
        using var rig = Rig.Create();
        rig.Inner.Respond = _ => Response(100, 40);
        await rig.SendAsync(Q);
        await rig.SendAsync(Q);

        Assert.Equal(new TokenUsage { InputTokens = 100, OutputTokens = 40 }, rig.Observer.Outcomes[1].MatchedUsage);
        Assert.Empty(rig.Metrics.Of(Saved));
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(-1L, 40L, 40L)] // nonsense is dropped, and does not cost the answer its place in the cache
    public async Task An_answer_with_missing_or_odd_counts_is_still_served(long? input, long? output, long? saved)
    {
        using var rig = Rig.Serve();
        rig.Inner.Respond = _ => Response(input, output);
        await rig.SendAsync(Q);
        await rig.SendAsync(Q);

        Assert.Equal(ChatOutcomeKind.ServedExact, rig.Observer.Outcomes[1].Kind);
        Assert.Equal(saved is null ? null : new TokenUsage { OutputTokens = saved }, rig.Observer.Outcomes[1].MatchedUsage);
        Assert.Equal(saved ?? 0, rig.Metrics.Sum(Saved));
    }

    private static ChatResponse Response(long? input, long? output) => new(new ChatMessage(ChatRole.Assistant, "answer"))
    {
        FinishReason = ChatFinishReason.Stop,
        Usage = new UsageDetails { InputTokenCount = input, OutputTokenCount = output },
    };
}
