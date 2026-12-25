using Semdis.Abstractions.Sources;

namespace Semdis.Abstractions.Interfaces;

/// <summary>Decides whether an answer may be cached with the sources it came from, for example only when every document is from a trusted place.</summary>
/// <remarks>
/// It runs before every write that has sources, after the cache dropped the parts it does not save and checked its limits. It must be fast,
/// must not do I/O, and may be called from many threads. An exception counts as a refusal.
/// </remarks>
public interface ISourcePolicy
{
    /// <summary>Decides on one write.</summary>
    /// <param name="context">What is about to be saved.</param>
    /// <returns>The decision. <see langword="default"/> refuses.</returns>
    SourceDecision Evaluate(SourcePolicyContext context);
}
