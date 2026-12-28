using Microsoft.Extensions.Options;

namespace Semdis.Extensions.AI.Tests;

public sealed class OptionsValidationTests
{
    public static TheoryData<string> BadValues =>
    [
        "mode", "temperature_high", "temperature_negative", "timeout_zero", "timeout_too_long", "observe_embedding_too_long", "stage_over_budget", "question_zero", "admit_zero", "buffer_zero",
        "captured_zero", "captured_huge", "empty_trusted_key", "bad_ttl", "served_age_zero", "candidates_zero", "candidates_huge", "near_miss_zero", "near_miss_nan", "negative_throttle",
    ];

    [Fact]
    public void Defaults_are_valid_and_observe()
    {
        var options = new SemdisChatOptions();

        Assert.True(new SemdisChatOptionsValidator().Validate("c", options).Succeeded);
        Assert.Equal(SemdisChatMode.Observe, options.Mode);
        Assert.True(options.ConcurrentProbe);
        Assert.False(options.CaptureText);
        Assert.Equal(0.2f, options.MaxTemperature);
        Assert.Equal(UnsetTemperaturePolicy.Bypass, options.UnsetTemperature);
    }

    [Fact]
    public void Serve_defaults_are_valid()
    {
        var options = new SemdisChatOptions { Mode = SemdisChatMode.Serve };

        Assert.True(new SemdisChatOptionsValidator().Validate("c", options).Succeeded);
        Assert.Equal(TimeSpan.FromMilliseconds(100), options.Timeouts.Verifier);
        Assert.Equal(32, options.ReplayChunkChars);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4097)]
    [InlineData(-5)]
    public void Replay_chunk_size_outside_one_to_4096_is_rejected(int chars)
    {
        ValidateOptionsResult result = new SemdisChatOptionsValidator().Validate("c", new SemdisChatOptions { ReplayChunkChars = chars });

        Assert.True(result.Failed);
        Assert.Contains("ReplayChunkChars", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31_000)]
    public void Verifier_timeout_must_be_positive_and_within_the_global_cap(int milliseconds)
    {
        var options = new SemdisChatOptions();
        options.Timeouts.Verifier = TimeSpan.FromMilliseconds(milliseconds);

        ValidateOptionsResult result = new SemdisChatOptionsValidator().Validate("c", options);

        Assert.True(result.Failed);
        Assert.Contains("Verifier", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void A_small_total_budget_stays_valid_because_the_verifier_deadline_is_clamped_at_run_time()
    {
        var options = new SemdisChatOptions();
        options.Timeouts.TotalPreProviderBudget = TimeSpan.FromMilliseconds(60);
        options.Timeouts.Embedding = TimeSpan.FromMilliseconds(50);

        Assert.True(new SemdisChatOptionsValidator().Validate("c", options).Succeeded);
    }

    [Theory]
    [MemberData(nameof(BadValues))]
    public void Bad_values_are_rejected_naming_the_cache(string row)
    {
        var options = new SemdisChatOptions();
        switch (row)
        {
            case "mode":
                options.Mode = (SemdisChatMode)7;
                break;
            case "temperature_high":
                options.MaxTemperature = 2.5f;
                break;
            case "temperature_negative":
                options.MaxTemperature = -0.1f;
                break;
            case "timeout_zero":
                options.Timeouts.ExactLookup = TimeSpan.Zero;
                break;
            case "timeout_too_long":
                options.Timeouts.Admission = TimeSpan.FromSeconds(31);
                break;
            case "observe_embedding_too_long":
                options.Timeouts.ObserveEmbedding = TimeSpan.FromSeconds(31);
                break;
            case "stage_over_budget":
                options.Timeouts.Embedding = TimeSpan.FromMilliseconds(500);
                break;
            case "question_zero":
                options.MaxQuestionChars = 0;
                options.MaxSemanticQuestionChars = 0;
                break;
            case "admit_zero":
                options.MaxAdmitChars = 0;
                break;
            case "buffer_zero":
                options.MaxStreamBufferChars = 0;
                break;
            case "captured_zero":
                options.MaxCapturedChars = 0;
                break;
            case "captured_huge":
                options.MaxCapturedChars = 5000;
                break;
            case "empty_trusted_key":
                options.TrustedAdditionalProperties.Add(" ");
                break;
            case "bad_ttl":
                options.EntryTimeToLive = TimeSpan.FromSeconds(-5);
                break;
            case "served_age_zero":
                options.MaxServedAge = TimeSpan.Zero;
                break;
            case "candidates_zero":
                options.MaxCandidates = 0;
                break;
            case "candidates_huge":
                options.MaxCandidates = 9;
                break;
            case "near_miss_zero":
                options.NearMissFloor = 0f;
                break;
            case "near_miss_nan":
                options.NearMissFloor = float.NaN;
                break;
            default:
                options.LogThrottle = TimeSpan.FromSeconds(-1);
                break;
        }

        ValidateOptionsResult result = new SemdisChatOptionsValidator().Validate("faq", options);

        Assert.True(result.Failed);
        Assert.Contains("'faq'", string.Concat(result.Failures), StringComparison.Ordinal);
    }

    [Fact]
    public void A_near_miss_floor_must_be_below_a_known_cache_threshold()
    {
        var validator = new SemdisChatOptionsValidator(0.8f);

        Assert.Contains("NearMissFloor", validator.Validate("c", new SemdisChatOptions { NearMissFloor = 0.8f }).FailureMessage, StringComparison.Ordinal);
        Assert.True(validator.Validate("c", new SemdisChatOptions { NearMissFloor = 0.79f }).Succeeded);
    }

    [Fact]
    public void Clone_copies_everything()
    {
        var options = new SemdisChatOptions { Mode = SemdisChatMode.Bypass, CaptureText = true, CaptureReviewSamples = true, FingerprintSalt = "s", EntryTimeToLive = TimeSpan.FromHours(1), MaxServedAge = TimeSpan.FromHours(6), MaxCandidates = 3, NearMissFloor = 0.5f };
        options.Timeouts.Embedding = TimeSpan.FromMilliseconds(123);
        options.Timeouts.ObserveEmbedding = TimeSpan.FromSeconds(7);
        options.Bypass.Tools = false;
        options.TrustedAdditionalProperties.Add("k");

        SemdisChatOptions copy = options.Clone();

        Assert.Equal(SemdisChatMode.Bypass, copy.Mode);
        Assert.True(copy.CaptureText);
        Assert.True(copy.CaptureReviewSamples);
        Assert.Equal("s", copy.FingerprintSalt);
        Assert.Equal(TimeSpan.FromHours(6), copy.MaxServedAge);
        Assert.Equal(3, copy.MaxCandidates);
        Assert.Equal(0.5f, copy.NearMissFloor);
        Assert.Equal(TimeSpan.FromMilliseconds(123), copy.Timeouts.Embedding);
        Assert.Equal(TimeSpan.FromSeconds(7), copy.Timeouts.ObserveEmbedding);
        Assert.False(copy.Bypass.Tools);
        Assert.Contains("k", copy.TrustedAdditionalProperties);
        Assert.NotSame(options.Timeouts, copy.Timeouts);
    }
}
