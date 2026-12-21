namespace Semdis.Eval;

/// <summary>One lookup in the populated-cache experiment.</summary>
/// <param name="Similarity">The best match's similarity, 0 when the cache found nothing.</param>
/// <param name="Kind">What the lookup asks.</param>
/// <param name="IsCorrect"><see langword="true"/> when the best match is in the query's own duplicate group.</param>
public sealed record PopulatedLookup(float Similarity, LookupKind Kind, bool IsCorrect);
