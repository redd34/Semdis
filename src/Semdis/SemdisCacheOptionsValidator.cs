using Microsoft.Extensions.Options;
using Semdis.Abstractions.Caching;
using Semdis.Constants;

namespace Semdis;

/// <summary>Validates <see cref="SemdisCacheOptions"/> and names the cache in every message.</summary>
public class SemdisCacheOptionsValidator : IValidateOptions<SemdisCacheOptions>
{
    /// <inheritdoc/>
    public ValidateOptionsResult Validate(string? name, SemdisCacheOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string cache = string.IsNullOrEmpty(name) ? SemdisConstants.Defaults.UnnamedCacheDisplayName : name;
        List<string> failures = [];
        if (options.SimilarityThreshold is not { } threshold)
        {
            failures.Add($"Cache '{cache}': SimilarityThreshold is required (Semdis:Caches:{cache}:SimilarityThreshold or Configure(o => o.SimilarityThreshold = ...)). There is no default.");
        }
        else if (!(threshold > 0f && threshold <= SemdisConstants.Limits.MaxSimilarityThreshold))
        {
            failures.Add($"Cache '{cache}': SimilarityThreshold must be greater than 0 and at most 1, but was {threshold}.");
        }

        if (!Enum.IsDefined(options.ExactMatch))
        {
            failures.Add($"Cache '{cache}': ExactMatch is not a defined mode.");
        }

        if (options.TimeToLive is { } ttl && ttl != Timeout.InfiniteTimeSpan && ttl <= TimeSpan.Zero)
        {
            failures.Add($"Cache '{cache}': TimeToLive must be positive or infinite.");
        }

        SemdisLimitsOptions limits = options.Limits;
        if (limits.MaxEntries is <= 0 || limits.MaxBytes is <= 0 || limits.MaxEntryBytes is <= 0)
        {
            failures.Add($"Cache '{cache}': Limits must be positive when set.");
        }

        if (limits.MaxEntryBytes is { } entryBytes && limits.MaxBytes is { } totalBytes && entryBytes > totalBytes)
        {
            failures.Add($"Cache '{cache}': Limits:MaxEntryBytes ({entryBytes}) must not exceed Limits:MaxBytes ({totalBytes}).");
        }

        if (limits.MaxTenantShare is { } share)
        {
            if (!(share > 0 && share <= 1))
            {
                failures.Add($"Cache '{cache}': Limits:MaxTenantShare must be greater than 0 and at most 1, but was {share}.");
            }
            else if (limits.MaxEntries is null && limits.MaxBytes is null)
            {
                failures.Add($"Cache '{cache}': Limits:MaxTenantShare ({share}) is a share of Limits:MaxEntries and Limits:MaxBytes. Set at least one of them.");
            }
            else if (limits.MaxEntries is > 0 and { } entries && Math.Round(entries * share, SemdisConstants.Limits.TenantShareDecimals) < 1)
            {
                failures.Add($"Cache '{cache}': Limits:MaxTenantShare ({share}) of Limits:MaxEntries ({entries}) is less than one entry, so nothing could be stored.");
            }
        }

        SemdisSourceOptions sources = options.Sources;
        if (!Enum.IsDefined(sources.Save))
        {
            failures.Add($"Cache '{cache}': Sources:Save is not a defined value.");
        }

        if (sources.MaxSources is < 1 or > CacheEntryOptions.MaxSources)
        {
            failures.Add($"Cache '{cache}': Sources:MaxSources must be from 1 to {CacheEntryOptions.MaxSources}, but was {sources.MaxSources}.");
        }

        if (sources.MaxPassageChars < 1 || sources.MaxTotalBytes < 1)
        {
            failures.Add($"Cache '{cache}': Sources:MaxPassageChars and Sources:MaxTotalBytes must be positive.");
        }

        if (sources.MetadataFields.Count > 0 && sources.Save == SemdisSourceContent.Ids)
        {
            failures.Add($"Cache '{cache}': Sources:MetadataFields is set, but Sources:Save is Ids, which saves no metadata. Use References or Passages.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
