using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Eligibility;

/// <summary>
/// A template for eligibility policies. <see cref="Evaluate"/> runs the built-in rules first and the custom rules second, and the first reason wins,
/// so custom rules can only add bypasses.
/// </summary>
public abstract class ChatEligibilityPolicyBase : IChatEligibilityPolicy
{
    /// <inheritdoc/>
    public virtual BypassReason? Evaluate(ChatRequestView request, SemdisChatOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        return EvaluateBuiltInRules(request, options) ?? EvaluateCustomRules(request, options);
    }

    /// <summary>Evaluates the built-in safety rules.</summary>
    /// <param name="request">The request.</param>
    /// <param name="options">The options snapshot of the request.</param>
    /// <returns>A reason to bypass, or <see langword="null"/> when no built-in rule objects.</returns>
    protected abstract BypassReason? EvaluateBuiltInRules(ChatRequestView request, SemdisChatOptions options);

    /// <summary>Evaluates the custom rules, which run after the built-in rules.</summary>
    /// <param name="request">The request.</param>
    /// <param name="options">The options snapshot of the request.</param>
    /// <returns>A reason to bypass, or <see langword="null"/> when no custom rule objects.</returns>
    protected abstract BypassReason? EvaluateCustomRules(ChatRequestView request, SemdisChatOptions options);
}
