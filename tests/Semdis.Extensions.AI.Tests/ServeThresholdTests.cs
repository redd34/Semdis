using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Semdis.Extensions.AI.Runtime;

namespace Semdis.Extensions.AI.Tests;

/// <summary><c>ServeSimilarityThreshold</c>: a stricter bar for serving a semantic hit than for finding one.</summary>
public sealed class ServeThresholdTests
{
    private const string Stored = "how do i return an item";
    private const string Similar = "can i send an item back";

    // Two unit vectors with a cosine of 0.95: a semantic hit for the cache's 0.9 threshold.
    private static readonly float[] s_stored = [1f, 0f, 0f, 0f, 0f, 0f, 0f, 0f];
    private static readonly float[] s_similar = [0.95f, MathF.Sqrt(1f - (0.95f * 0.95f)), 0f, 0f, 0f, 0f, 0f, 0f];

    [Fact]
    public async Task Semantic_hit_at_or_above_the_serve_threshold_is_served()
    {
        using var rig = Rig.Serve(o => o.ServeSimilarityThreshold = 0.93f);
        await WarmAsync(rig);

        ChatResponse response = await AskSimilarAsync(rig);

        Assert.Equal("answer 1", response.Text);
        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal(ChatOutcomeKind.ServedSemantic, rig.Observer.Outcomes[1].Kind);
    }

    [Fact]
    public async Task Semantic_hit_below_the_serve_threshold_calls_the_provider_once_and_skips_the_verifier()
    {
        ScriptedVerifier verifier = ScriptedVerifier.Accepting();
        using var rig = Rig.Serve(o => o.ServeSimilarityThreshold = 0.97f, deps: d => d.Verifier = verifier);
        await WarmAsync(rig);

        ChatResponse response = await AskSimilarAsync(rig);

        Assert.Equal("answer 2", response.Text);
        Assert.Equal(2, rig.Inner.Calls);
        Assert.Equal(0, verifier.Calls);
        ChatCacheOutcome outcome = rig.Observer.Outcomes[1];
        Assert.Equal(ChatOutcomeKind.HitRejected, outcome.Kind);
        Assert.Equal("below_serve_threshold", outcome.RejectionCode);
        Assert.Equal(CacheMatchKind.Semantic, outcome.MatchKind);
        Assert.Null(outcome.FallbackStage); // a decision, not a failure
        Assert.Equal(1, rig.Metrics.Sum("semdis.chat.requests", ("semdis.outcome", "hit_rejected")));
    }

    // Without this the same question would miss for ever: every request finds the same too-distant neighbour.
    [Fact]
    public async Task Fresh_answer_after_a_hit_below_the_serve_threshold_is_stored_and_served_next_time()
    {
        using var rig = Rig.Serve(o => o.ServeSimilarityThreshold = 0.97f);
        await WarmAsync(rig);

        await AskSimilarAsync(rig);
        ChatResponse again = await AskSimilarAsync(rig);

        Assert.Equal("answer 2", again.Text);
        Assert.Equal(2, rig.Inner.Calls);
        Assert.Equal(ChatAdmissionResult.Stored, rig.Observer.Outcomes[1].Admission);
        Assert.Equal(ChatOutcomeKind.ServedExact, rig.Observer.Outcomes[2].Kind);
    }

    [Fact]
    public async Task Semantic_hit_with_a_NaN_similarity_is_never_served_under_a_serve_threshold()
    {
        using var rig = Rig.Serve(o => o.ServeSimilarityThreshold = 0.95f);
        await WarmAsync(rig);
        rig.Store.MapSimilar = r => r.IsHit ? CacheLookupResult.SemanticHit(r.Entry, float.NaN) : r;

        ChatResponse response = await AskSimilarAsync(rig);

        Assert.Equal("answer 2", response.Text);
        Assert.Equal("below_serve_threshold", rig.Observer.Outcomes[1].RejectionCode);
    }

    [Fact]
    public async Task Without_a_serve_threshold_the_cache_threshold_decides()
    {
        using var rig = Rig.Serve();
        await WarmAsync(rig);

        ChatResponse response = await AskSimilarAsync(rig);

        Assert.Equal("answer 1", response.Text);
        Assert.Null(rig.Options.CurrentValue.ServeSimilarityThreshold);
    }

    [Fact]
    public async Task Exact_hit_is_served_whatever_the_serve_threshold()
    {
        using var rig = Rig.Serve(o => o.ServeSimilarityThreshold = 1f);
        await rig.SendAsync(Stored);

        ChatResponse response = await rig.SendAsync(Stored);

        Assert.Equal("answer 1", response.Text);
        Assert.Equal(ChatOutcomeKind.ServedExact, rig.Observer.Outcomes[1].Kind);
    }

    [Fact]
    public async Task Serve_threshold_applies_to_the_next_request_after_a_reload()
    {
        using var rig = Rig.Serve();
        await WarmAsync(rig);

        rig.Options.Set(new SemdisChatOptions { Mode = SemdisChatMode.Serve, ServeSimilarityThreshold = 0.97f }, rig.Name);
        ChatResponse response = await AskSimilarAsync(rig);

        Assert.Equal("answer 2", response.Text);
        Assert.Equal("below_serve_threshold", rig.Observer.Outcomes[1].RejectionCode);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-0.5f)]
    [InlineData(1.01f)]
    [InlineData(float.NaN)]
    public void Serve_threshold_outside_zero_to_one_is_rejected(float threshold)
    {
        ValidateOptionsResult result = new SemdisChatOptionsValidator().Validate("c", new SemdisChatOptions { ServeSimilarityThreshold = threshold });

        Assert.True(result.Failed);
        Assert.Contains("ServeSimilarityThreshold", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Serve_threshold_below_a_known_cache_threshold_is_rejected()
    {
        var below = new SemdisChatOptions { ServeSimilarityThreshold = 0.85f };
        var equal = new SemdisChatOptions { ServeSimilarityThreshold = 0.9f };

        ValidateOptionsResult result = new SemdisChatOptionsValidator(0.9f).Validate("c", below);

        Assert.True(result.Failed);
        Assert.Contains("ServeSimilarityThreshold", result.FailureMessage, StringComparison.Ordinal);
        Assert.True(new SemdisChatOptionsValidator(0.9f).Validate("c", equal).Succeeded);
        Assert.True(new SemdisChatOptionsValidator().Validate("c", below).Succeeded); // the cache is not known here
    }

    [Fact]
    public void Middleware_refuses_to_start_with_a_serve_threshold_below_its_cache_threshold()
    {
        // A valid rig first, so its listeners are disposed; then a runtime over the same cache (threshold 0.9) that starts with the bad value.
        using var rig = Rig.Serve();
        rig.Options.Set(new SemdisChatOptions { Mode = SemdisChatMode.Serve, ServeSimilarityThreshold = 0.8f }, rig.Name);

        OptionsValidationException ex = Assert.Throws<OptionsValidationException>(() => new ChatRuntime(rig.Inner, rig.Cache, new SemdisChatDependenciesBuilder(rig).Create()));

        Assert.Contains("ServeSimilarityThreshold", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reload_with_a_serve_threshold_below_the_cache_threshold_keeps_the_last_good_options()
    {
        using var rig = Rig.Serve();
        await WarmAsync(rig);

        rig.Options.Set(new SemdisChatOptions { Mode = SemdisChatMode.Observe, ServeSimilarityThreshold = 0.5f }, rig.Name);
        ChatResponse response = await AskSimilarAsync(rig);

        Assert.Equal("answer 1", response.Text); // still Serve
        Assert.Equal(1, rig.Metrics.Sum("semdis.chat.config.reload.failures"));
    }

    private static async Task WarmAsync(Rig rig)
    {
        rig.Embedder.FixedVector = s_stored;
        await rig.SendAsync(Stored);
    }

    private static Task<ChatResponse> AskSimilarAsync(Rig rig)
    {
        rig.Embedder.FixedVector = s_similar;
        return rig.SendAsync(Similar);
    }
}
