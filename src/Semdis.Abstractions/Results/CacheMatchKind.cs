namespace Semdis.Abstractions.Results;

/// <summary>
/// Describes how a lookup was satisfied.
/// </summary>
public enum CacheMatchKind
{
    /// <summary>No entry in the scope matched.</summary>
    None = 0,

    /// <summary>An entry with identical question text was found in the scope.</summary>
    Exact = 1,

    /// <summary>
    /// The entry with the highest cosine similarity in the scope met the similarity threshold.
    /// </summary>
    Semantic = 2,
}
