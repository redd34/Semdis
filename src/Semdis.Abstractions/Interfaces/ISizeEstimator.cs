using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Constants;

namespace Semdis.Abstractions.Interfaces;

/// <summary>Estimates the memory an entry costs, counted against the store's byte budget.</summary>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public interface ISizeEstimator
{
    /// <summary>Estimates the cost of one entry.</summary>
    /// <param name="question">The question as stored.</param>
    /// <param name="canonicalKey">The exact-match key; the same instance as <paramref name="question"/> when already canonical.</param>
    /// <param name="response">The response text.</param>
    /// <param name="dimensions">The embedding length.</param>
    /// <param name="tags">The entry's tags.</param>
    /// <param name="hasExpiry">Whether the entry expires.</param>
    /// <returns>The estimated bytes.</returns>
    long Estimate(string question, string canonicalKey, string response, int dimensions, string[] tags, bool hasExpiry);
}
