using Microsoft.Extensions.Options;
using Semdis.Extensions.AI.Constants;

namespace Semdis.Extensions.AI.Options;

/// <summary>Validates <see cref="SemdisChatOptions"/>.</summary>
public class SemdisChatOptionsValidator : IValidateOptions<SemdisChatOptions>
{
    private readonly float? _cacheSimilarityThreshold;

    /// <summary>Initializes a new instance of the <see cref="SemdisChatOptionsValidator"/> class that does not know the cache.</summary>
    public SemdisChatOptionsValidator()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="SemdisChatOptionsValidator"/> class that also checks the options against their cache.</summary>
    /// <param name="cacheSimilarityThreshold">The similarity threshold of the cache; <c>ServeSimilarityThreshold</c> cannot be below it, and <c>NearMissFloor</c> must be.</param>
    public SemdisChatOptionsValidator(float cacheSimilarityThreshold) => _cacheSimilarityThreshold = cacheSimilarityThreshold;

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

        if (options.MaxTemperature is < ChatConstants.Limits.MinTemperature or > ChatConstants.Limits.MaxTemperature || float.IsNaN(options.MaxTemperature))
        {
            failures.Add($"{prefix}: MaxTemperature must be in [{ChatConstants.Limits.MinTemperature:0}, {ChatConstants.Limits.MaxTemperature:0}].");
        }

        if (!Enum.IsDefined(options.UnsetTemperature))
        {
            failures.Add($"{prefix}: UnsetTemperature is not a defined value.");
        }

        Positive(failures, prefix, nameof(options.MaxQuestionChars), options.MaxQuestionChars);
        Positive(failures, prefix, nameof(options.MaxSemanticQuestionChars), options.MaxSemanticQuestionChars);
        Positive(failures, prefix, nameof(options.MaxAdmitChars), options.MaxAdmitChars);
        Positive(failures, prefix, nameof(options.MaxStreamBufferChars), options.MaxStreamBufferChars);
        if (options.MaxCapturedChars is < ChatConstants.Limits.MinCapturedChars or > ChatConstants.Limits.MaxCapturedChars)
        {
            failures.Add($"{prefix}: MaxCapturedChars must be in [{ChatConstants.Limits.MinCapturedChars}, {ChatConstants.Limits.MaxCapturedChars}].");
        }

        if (options.ReplayChunkChars is < ChatConstants.Limits.MinReplayChunkChars or > ChatConstants.Limits.MaxReplayChunkChars)
        {
            failures.Add($"{prefix}: ReplayChunkChars must be in [{ChatConstants.Limits.MinReplayChunkChars}, {ChatConstants.Limits.MaxReplayChunkChars}].");
        }

        if (options.MaxCandidates is < ChatConstants.Limits.MinCandidates or > ChatConstants.Limits.MaxCandidates)
        {
            failures.Add($"{prefix}: MaxCandidates must be in [{ChatConstants.Limits.MinCandidates}, {ChatConstants.Limits.MaxCandidates}].");
        }

        if (options.ServeSimilarityThreshold is { } serve)
        {
            if (serve is <= 0f or > 1f || float.IsNaN(serve))
            {
                failures.Add($"{prefix}: ServeSimilarityThreshold must be in (0, 1].");
            }
            else if (_cacheSimilarityThreshold is { } cache && serve < cache)
            {
                // The cache never returns a hit below its own threshold, so a lower value would silently do nothing.
                failures.Add($"{prefix}: ServeSimilarityThreshold ({serve.ToString(System.Globalization.CultureInfo.InvariantCulture)}) cannot be below the cache's similarity threshold ({cache.ToString(System.Globalization.CultureInfo.InvariantCulture)}).");
            }
        }

        if (options.NearMissFloor is { } nearMiss)
        {
            if (nearMiss is <= 0f or > 1f || float.IsNaN(nearMiss))
            {
                failures.Add($"{prefix}: NearMissFloor must be in (0, 1].");
            }
            else if (_cacheSimilarityThreshold is { } cache && nearMiss >= cache)
            {
                // Everything at or above the threshold is a hit, so nothing would ever be reported.
                failures.Add($"{prefix}: NearMissFloor ({nearMiss.ToString(System.Globalization.CultureInfo.InvariantCulture)}) must be below the cache's similarity threshold ({cache.ToString(System.Globalization.CultureInfo.InvariantCulture)}).");
            }
        }

        if (options.MaxServedAge <= TimeSpan.Zero)
        {
            failures.Add($"{prefix}: MaxServedAge must be positive.");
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
        CheckTimeout(failures, prefix, nameof(t.ObserveEmbedding), t.ObserveEmbedding, ChatConstants.Limits.MaxTimeout);
        CheckTimeout(failures, prefix, nameof(t.SemanticLookup), t.SemanticLookup, t.TotalPreProviderBudget);
        CheckTimeout(failures, prefix, nameof(t.Admission), t.Admission, ChatConstants.Limits.MaxTimeout);
        CheckTimeout(failures, prefix, nameof(t.MaxPostProviderWait), t.MaxPostProviderWait, ChatConstants.Limits.MaxTimeout);
        // The verifier runs inside the pre-provider budget, but a budget below the verifier default stays valid: at run time the verifier gets the smaller of the two.
        CheckTimeout(failures, prefix, nameof(t.Verifier), t.Verifier, ChatConstants.Limits.MaxTimeout);
        CheckTimeout(failures, prefix, nameof(t.TotalPreProviderBudget), t.TotalPreProviderBudget, ChatConstants.Limits.MaxTimeout);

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
        if (value <= TimeSpan.Zero || value > ChatConstants.Limits.MaxTimeout || value > max)
        {
            failures.Add($"{prefix}: Timeouts.{property} must be positive, at most {ChatConstants.Limits.MaxTimeout.TotalSeconds:0} seconds, and within its enclosing budget ({max.TotalMilliseconds:0} ms).");
        }
    }
}
