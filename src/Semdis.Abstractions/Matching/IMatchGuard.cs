using System.Diagnostics.CodeAnalysis;

namespace Semdis;

/// <summary>A final veto on the winning semantic candidate, for example a lexical check.</summary>
/// <remarks>Called while the scope's read lock is held, on the winner only. Runs concurrently with other lookups, so it must be fast and thread-safe. It must not call back into the store, and any lock it takes must be a leaf lock.</remarks>
[Experimental("SEMDIS001")]
public interface IMatchGuard
{
    /// <summary>Returns whether the candidate may be returned as a hit.</summary>
    /// <param name="candidate">The candidate.</param>
    /// <returns><see langword="true"/> to accept.</returns>
    bool Accept(in MatchCandidate candidate);
}
