using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Sources;
using Semdis.Constants;

namespace Semdis.Stores;

/// <summary>
/// Applies the source settings of a cache to its store, whatever store it is. Before a write it drops the parts of the sources that the cache does
/// not save, checks the limits and asks the policy; an answer that fails is not written, and nothing is cut short. On a read it drops the same parts,
/// so a stricter setting also holds for entries written before it.
/// </summary>
/// <param name="cacheName">The cache name.</param>
/// <param name="inner">The store.</param>
/// <param name="options">What to save, and the limits.</param>
/// <param name="policy">The policy, or <see langword="null"/> for none.</param>
/// <param name="maxEntryBytes">The largest entry, for a store that has no size limits of its own, or <see langword="null"/>.</param>
public class SourceGuardStore(string cacheName, ISemdisStore inner, SemdisSourceOptions options, ISourcePolicy? policy = null, long? maxEntryBytes = null) : ISemdisStore
{
    private readonly SemdisSourceContent _save = options.Save;
    private readonly HashSet<string> _metadataFields = new(options.MetadataFields, StringComparer.Ordinal);
    private readonly int _maxSources = options.MaxSources;
    private readonly int _maxPassageChars = options.MaxPassageChars;
    private readonly int _maxTotalBytes = options.MaxTotalBytes;
    private readonly bool _tagSources = options.AllowRemovalBySource;

    /// <inheritdoc/>
    public float SimilarityThreshold => inner.SimilarityThreshold;

    /// <inheritdoc/>
    public ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default) => inner.GetStatsAsync(cancellationToken);

    /// <inheritdoc/>
    public ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Write write = Check(scope, question, response, embedding, options);
        if (write.Rejection is not { } rejection)
        {
            return inner.StoreAsync(scope, question, write.Response, embedding, write.Options, cancellationToken);
        }

        string message = string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.EntryRefused, rejection.Reason);
        throw rejection.Status == StoreStatus.RejectedTooLarge ? new CacheEntryTooLargeException(message) : new CacheEntryRefusedException(message);
    }

    /// <inheritdoc/>
    public ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Write write = Check(scope, question, response, embedding, options);
        return write.Rejection is { } rejection
            ? new ValueTask<StoreResult>(rejection)
            : inner.TryStoreAsync(scope, question, write.Response, embedding, write.Options, cancellationToken);
    }

    /// <inheritdoc/>
    public ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default) =>
        ReadAsync(inner.FindExactAsync(scope, question, cancellationToken));

    /// <inheritdoc/>
    public ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default) =>
        ReadAsync(inner.FindSimilarAsync(scope, embedding, threshold, cancellationToken));

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyList<CacheLookupResult>> FindCandidatesAsync(CacheScope scope, ReadOnlyMemory<float> embedding, int count, float? threshold = null, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<CacheLookupResult> found = await inner.FindCandidatesAsync(scope, embedding, count, threshold, cancellationToken).ConfigureAwait(false);
        return [.. found.Select(Read).Where(result => result.IsHit)];
    }

    /// <inheritdoc/>
    public ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default) => inner.GetScopeVersionAsync(scope, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default) => inner.RemoveAsync(scope, entryId, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default) => inner.RemoveScopeAsync(scope, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<int> RemoveTenantAsync(string tenantId, CancellationToken cancellationToken = default) => inner.RemoveTenantAsync(tenantId, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default) => inner.RemoveByTagAsync(scope, tag, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<int> CompactAsync(CancellationToken cancellationToken = default) => inner.CompactAsync(cancellationToken);

    private Write Check(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrEmpty(question);
        ArgumentNullException.ThrowIfNull(response);
        if (_save == SemdisSourceContent.None)
        {
            response = response.WithoutSources();
        }

        // The cheap checks come first, so a flood is not copied and written out only to be refused.
        CachedResponse kept = response;
        if (response.Sources.Count > _maxSources)
        {
            return TooLarge(0, SemdisConstants.Rejections.SourceCount);
        }

        if (_save == SemdisSourceContent.Passages && response.Sources.Any(source => source.Passage?.Length > _maxPassageChars))
        {
            return TooLarge(0, SemdisConstants.Rejections.PassageLength);
        }

        kept = Project(response);
        long bytes = 0;
        if (kept.Sources.Count > 0)
        {
            bytes = Encoding.UTF8.GetByteCount(kept.SerializeSources()!);
            if (bytes > _maxTotalBytes)
            {
                return TooLarge(bytes, SemdisConstants.Rejections.SourceBytes);
            }

            if (Refusal(scope, question, kept.Sources) is { } code)
            {
                return new Write(kept, options, StoreResult.RejectedByPolicy(code));
            }

            if (_tagSources)
            {
                options = new CacheEntryOptions
                {
                    TimeToLive = options?.TimeToLive,
                    ExpectedScopeVersion = options?.ExpectedScopeVersion,
                    Tags = [.. (options?.Tags ?? []).Concat(kept.Sources.Select(source => source.RemovalTag)).Distinct(StringComparer.Ordinal)],
                };
            }
        }

        if (maxEntryBytes is { } limit)
        {
            bytes += Encoding.UTF8.GetByteCount(question)
                + (long)Encoding.UTF8.GetByteCount(kept.Text)
                + ((long)embedding.Length * sizeof(float))
                + (options?.Tags?.Distinct(StringComparer.Ordinal).Sum(tag => (long)Encoding.UTF8.GetByteCount(tag ?? string.Empty)) ?? 0);
            if (bytes > limit)
            {
                return TooLarge(bytes, SemdisConstants.Rejections.EntryBytes);
            }
        }

        return new Write(kept, options, null);

        Write TooLarge(long size, string reason) => new(kept, options, StoreResult.RejectedTooLarge(size) with { Reason = reason });
    }

    // The code of a refusal, or null when the policy accepts. A policy that fails must not let an answer in.
    private string? Refusal(CacheScope scope, string question, IReadOnlyList<CachedSource> sources)
    {
        if (policy is null)
        {
            return null;
        }

        try
        {
            SourceDecision decision = policy.Evaluate(new SourcePolicyContext(cacheName, scope, question, sources));
            return decision.Accepted ? null : decision.Code ?? SemdisConstants.Rejections.Policy;
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or InsufficientExecutionStackException))
        {
            return SemdisConstants.Rejections.PolicyError;
        }
    }

    private ValueTask<CacheLookupResult> ReadAsync(ValueTask<CacheLookupResult> pending)
    {
        if (!pending.IsCompletedSuccessfully)
        {
            return ReadLaterAsync(pending);
        }

#pragma warning disable VSTHRD103 // The task already completed successfully (checked above), so Result does not block.
        return new ValueTask<CacheLookupResult>(Read(pending.Result));
#pragma warning restore VSTHRD103
    }

    private async ValueTask<CacheLookupResult> ReadLaterAsync(ValueTask<CacheLookupResult> pending) => Read(await pending.ConfigureAwait(false));

    private CacheLookupResult Read(CacheLookupResult result)
    {
        if (!result.IsHit)
        {
            return result;
        }

        CacheEntry entry = result.Entry;
        CachedResponse kept = Project(entry.Response);
        if (ReferenceEquals(kept, entry.Response))
        {
            return result;
        }

        if (!kept.HasAnswer && kept.Sources.Count == 0)
        {
            return CacheLookupResult.Miss;
        }

        var reduced = new CacheEntry(entry.Id, entry.Scope, entry.Question, kept, entry.Tags, entry.ExpiresAt);
        return result.MatchKind == CacheMatchKind.Exact ? CacheLookupResult.ExactHit(reduced) : CacheLookupResult.SemanticHit(reduced, result.Similarity);
    }

    // The same instance when nothing has to go.
    private CachedResponse Project(CachedResponse response)
    {
        if (response.Sources.Count == 0)
        {
            return response;
        }

        if (_save == SemdisSourceContent.None)
        {
            return new CachedResponse(response.Text).WithUsage(response.Usage);
        }

        CachedSource[] kept = [.. response.Sources.Select(Project)];
        return kept.SequenceEqual(response.Sources, ReferenceEqualityComparer.Instance) ? response : new CachedResponse(response.Text, kept).WithUsage(response.Usage);
    }

    private CachedSource Project(CachedSource source)
    {
        if (_save == SemdisSourceContent.Ids)
        {
            return source is { Uri: null, Title: null, Passage: null, Citations.Count: 0, Metadata.Count: 0 } ? source : new CachedSource(source.Id) { Version = source.Version };
        }

        if (_save != SemdisSourceContent.Passages && source.Passage is not null)
        {
            source = source with { Passage = null };
        }

        return source.Metadata.Keys.All(_metadataFields.Contains)
            ? source
            : source with { Metadata = source.Metadata.Where(field => _metadataFields.Contains(field.Key)).ToDictionary(StringComparer.Ordinal) };
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Write(CachedResponse Response, CacheEntryOptions? Options, StoreResult? Rejection);
}
