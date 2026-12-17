using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>A pluggable bypass rule. Rules can only add bypasses: the built-in safety rules always run first.</summary>
public interface IChatBypassRule
{
    /// <summary>Gets the rule name, for diagnostics.</summary>
    string Name { get; }

    /// <summary>Evaluates a request. Synchronous and free of I/O.</summary>
    /// <param name="request">The request.</param>
    /// <param name="options">The options snapshot of this request.</param>
    /// <returns>A reason to bypass, or <see langword="null"/> when the rule does not object.</returns>
    BypassReason? Evaluate(ChatRequestView request, SemdisChatOptions options);
}
