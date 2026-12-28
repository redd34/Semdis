using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Matching;

namespace Semdis.Abstractions.Interfaces;

/// <summary>A final veto on a semantic candidate, for example a lexical check.</summary>
/// <remarks>Called while the scope's read lock is held: on the winner only, or on each entry found when a caller asks for several candidates. Runs concurrently with other lookups, so it must be fast and thread-safe. It must not call back into the store, and any lock it takes must be a leaf lock.</remarks>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public interface IMatchGuard
{
    /// <summary>Returns whether the candidate may be returned as a hit.</summary>
    /// <param name="candidate">The candidate.</param>
    /// <returns><see langword="true"/> to accept.</returns>
    bool Accept(in MatchCandidate candidate);
}
