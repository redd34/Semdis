using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: a hit carries the exact-match key instead of the question as it was stored, as a store that keeps only the key column.</summary>
public class QuestionLosingStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private static readonly UnicodeQuestionNormalizer s_normalizer = new(ignoreCase: false);

    public override async ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default)
        => KeyOnly(await base.FindExactAsync(scope, question, cancellationToken));

    public override async ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
        => KeyOnly(await base.FindSimilarAsync(scope, embedding, threshold, cancellationToken));

    private static CacheLookupResult KeyOnly(CacheLookupResult result)
    {
        if (!result.IsHit)
        {
            return result;
        }

        CacheEntry entry = result.Entry;
        var keyOnly = new CacheEntry(entry.Id, entry.Scope, s_normalizer.Canonicalize(entry.Question), entry.Response, entry.Tags, entry.ExpiresAt);
        return result.MatchKind == CacheMatchKind.Exact ? CacheLookupResult.ExactHit(keyOnly) : CacheLookupResult.SemanticHit(keyOnly, result.Similarity);
    }
}
