using Microsoft.Extensions.Options;

namespace Semdis.Extensions.AI.Tests;

public sealed class OptionsValidationTests
{
    public static TheoryData<string> BadValues =>
    [
        "mode", "temperature_high", "temperature_negative", "timeout_zero", "timeout_too_long", "stage_over_budget", "question_zero", "admit_zero", "buffer_zero",
        "captured_zero", "captured_huge", "empty_trusted_key", "bad_ttl", "negative_throttle",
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
            case "stage_over_budget":
                options.Timeouts.Embedding = TimeSpan.FromMilliseconds(500);
                break;
            case "question_zero":
                options.MaxQuestionChars = 0;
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
            default:
                options.LogThrottle = TimeSpan.FromSeconds(-1);
                break;
        }

        ValidateOptionsResult result = new SemdisChatOptionsValidator().Validate("faq", options);

        Assert.True(result.Failed);
        Assert.Contains("'faq'", string.Concat(result.Failures!), StringComparison.Ordinal);
    }

    [Fact]
    public void Clone_copies_everything()
    {
        var options = new SemdisChatOptions { Mode = SemdisChatMode.Bypass, CaptureText = true, FingerprintSalt = "s", EntryTimeToLive = TimeSpan.FromHours(1) };
        options.Timeouts.Embedding = TimeSpan.FromMilliseconds(123);
        options.Bypass.Tools = false;
        options.TrustedAdditionalProperties.Add("k");

        SemdisChatOptions copy = options.Clone();

        Assert.Equal(SemdisChatMode.Bypass, copy.Mode);
        Assert.True(copy.CaptureText);
        Assert.Equal("s", copy.FingerprintSalt);
        Assert.Equal(TimeSpan.FromMilliseconds(123), copy.Timeouts.Embedding);
        Assert.False(copy.Bypass.Tools);
        Assert.Contains("k", copy.TrustedAdditionalProperties);
        Assert.NotSame(options.Timeouts, copy.Timeouts);
    }
}
