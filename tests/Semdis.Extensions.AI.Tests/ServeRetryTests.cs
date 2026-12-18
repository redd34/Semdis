using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

/// <summary>A durable workflow that retries a step re-sends the same prompt. The retry must be answered from the cache, so the provider is paid once.</summary>
public sealed class ServeRetryTests
{
    private const string Prompt = "summarize the refund policy for order 4711";

    [Fact]
    public async Task Core_retry_exact_hit_test_same_prompt_twice_calls_the_provider_once()
    {
        using var rig = Rig.Serve();

        ChatResponse firstAttempt = await rig.SendAsync(Prompt);
        int embedsAfterFirst = rig.Embedder.Calls;
        ChatResponse retry = await rig.SendAsync(Prompt);

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal(firstAttempt.Text, retry.Text);
        Assert.Equal([ChatOutcomeKind.WouldMiss, ChatOutcomeKind.ServedExact], rig.Observer.Outcomes.Select(o => o.Kind));
        Assert.Equal(CacheMatchKind.Exact, rig.Observer.Outcomes[1].MatchKind);
        Assert.Equal(embedsAfterFirst, rig.Embedder.Calls); // the retry needed no embedding
    }

    [Fact]
    public async Task The_retry_is_served_even_when_the_first_attempt_was_a_stream()
    {
        using var rig = Rig.Serve();

        List<ChatResponseUpdate> first = await rig.StreamAsync(Prompt);
        ChatResponse retry = await rig.SendAsync(Prompt);

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal(string.Concat(first.Select(u => u.Text)), retry.Text);
    }

    [Fact]
    public async Task Many_retries_cost_one_provider_call()
    {
        using var rig = Rig.Serve();

        for (int i = 0; i < 10; i++)
        {
            await rig.SendAsync(Prompt);
        }

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal(9, rig.Observer.Outcomes.Count(o => o.Kind == ChatOutcomeKind.ServedExact));
    }
}
