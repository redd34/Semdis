using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Sources;

namespace Semdis.Sample;

/// <summary>Caches an answer only when every document it came from is in the reviewed part of the knowledge base.</summary>
public class TrustedSourcesOnly : ISourcePolicy
{
    /// <inheritdoc/>
    public SourceDecision Evaluate(SourcePolicyContext context) =>
        context.Sources.All(source => source.Id.StartsWith("kb/", StringComparison.Ordinal))
            ? SourceDecision.Accept
            : SourceDecision.Reject("not_reviewed");
}
