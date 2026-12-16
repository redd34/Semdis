using Microsoft.Extensions.Options;

namespace Semdis;

/// <summary>Validates <see cref="SemdisChatOptions"/>.</summary>
public sealed class SemdisChatOptionsValidator : IValidateOptions<SemdisChatOptions>
{
    private static readonly TimeSpan s_maxTimeout = TimeSpan.FromSeconds(30);

    /// <inheritdoc/>
    public ValidateOptionsResult Validate(string? name, SemdisChatOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        string prefix = $"Semdis chat options for cache '{name}'";

        if (options.ConfigurationError is { } error)
        {
            failures.Add($"{prefix}: configuration could not be bound ({error}).");
        }

        if (!Enum.IsDefined(options.Mode))
        {
            failures.Add($"{prefix}: Mode '{options.Mode}' is not a defined mode.");
        }

        if (options.MaxTemperature is < 0f or > 2f || float.IsNaN(options.MaxTemperature))
        {
            failures.Add($"{prefix}: MaxTemperature must be in [0, 2].");
        }

        if (!Enum.IsDefined(options.UnsetTemperature))
        {
            failures.Add($"{prefix}: UnsetTemperature is not a defined value.");
        }

        Positive(failures, prefix, nameof(options.MaxQuestionChars), options.MaxQuestionChars);
        Positive(failures, prefix, nameof(options.MaxAdmitChars), options.MaxAdmitChars);
        Positive(failures, prefix, nameof(options.MaxStreamBufferChars), options.MaxStreamBufferChars);
        if (options.MaxCapturedChars is < 1 or > 4096)
        {
            failures.Add($"{prefix}: MaxCapturedChars must be in [1, 4096].");
        }

        if (options.LogThrottle < TimeSpan.Zero)
        {
            failures.Add($"{prefix}: LogThrottle cannot be negative.");
        }

        if (options.EntryTimeToLive is { } ttl && ttl <= TimeSpan.Zero && ttl != Timeout.InfiniteTimeSpan)
        {
            failures.Add($"{prefix}: EntryTimeToLive must be positive or infinite.");
        }

        SemdisChatTimeouts t = options.Timeouts;
        CheckTimeout(failures, prefix, nameof(t.ScopeResolution), t.ScopeResolution, t.TotalPreProviderBudget);
        CheckTimeout(failures, prefix, nameof(t.ExactLookup), t.ExactLookup, t.TotalPreProviderBudget);
        CheckTimeout(failures, prefix, nameof(t.Embedding), t.Embedding, t.TotalPreProviderBudget);
        CheckTimeout(failures, prefix, nameof(t.SemanticLookup), t.SemanticLookup, t.TotalPreProviderBudget);
        CheckTimeout(failures, prefix, nameof(t.Admission), t.Admission, s_maxTimeout);
        CheckTimeout(failures, prefix, nameof(t.MaxPostProviderWait), t.MaxPostProviderWait, s_maxTimeout);
        CheckTimeout(failures, prefix, nameof(t.TotalPreProviderBudget), t.TotalPreProviderBudget, s_maxTimeout);

        if (options.TrustedAdditionalProperties.Any(string.IsNullOrWhiteSpace))
        {
            failures.Add($"{prefix}: TrustedAdditionalProperties cannot contain an empty key.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void Positive(List<string> failures, string prefix, string property, int value)
    {
        if (value <= 0)
        {
            failures.Add($"{prefix}: {property} must be positive.");
        }
    }

    private static void CheckTimeout(List<string> failures, string prefix, string property, TimeSpan value, TimeSpan max)
    {
        if (value <= TimeSpan.Zero || value > s_maxTimeout || value > max)
        {
            failures.Add($"{prefix}: Timeouts.{property} must be positive, at most 30 seconds, and within its enclosing budget ({max.TotalMilliseconds:0} ms).");
        }
    }
}
