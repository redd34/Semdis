using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Admission;

/// <summary>
/// A template for admission policies. <see cref="Evaluate"/> runs the checks in a fixed order and the first one that returns a decision wins; when none does, the response is allowed.
/// Override only the checks that differ.
/// </summary>
public abstract class ChatAdmissionPolicyBase : IChatAdmissionPolicy
{
    /// <inheritdoc/>
    public virtual ChatAdmissionDecision Evaluate(ChatAdmissionCandidate candidate, SemdisChatOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return CheckFinishReason(candidate, options)
            ?? CheckAssistantMessage(candidate, options)
            ?? CheckContent(candidate, options)
            ?? CheckSize(candidate, options)
            ?? CheckEmpty(candidate, options)
            ?? ChatAdmissionDecision.Allow;
    }

    /// <summary>Checks the finish reason.</summary>
    /// <param name="candidate">The candidate.</param>
    /// <param name="options">The options snapshot of the request.</param>
    /// <returns>A rejection, or <see langword="null"/> when this check does not object.</returns>
    protected virtual ChatAdmissionDecision? CheckFinishReason(ChatAdmissionCandidate candidate, SemdisChatOptions options) => null;

    /// <summary>Checks that the response is exactly one assistant message.</summary>
    /// <param name="candidate">The candidate.</param>
    /// <param name="options">The options snapshot of the request.</param>
    /// <returns>A rejection, or <see langword="null"/> when this check does not object.</returns>
    protected virtual ChatAdmissionDecision? CheckAssistantMessage(ChatAdmissionCandidate candidate, SemdisChatOptions options) => null;

    /// <summary>Checks the kind of content: non-text content, continuation tokens and background responses.</summary>
    /// <param name="candidate">The candidate.</param>
    /// <param name="options">The options snapshot of the request.</param>
    /// <returns>A rejection, or <see langword="null"/> when this check does not object.</returns>
    protected virtual ChatAdmissionDecision? CheckContent(ChatAdmissionCandidate candidate, SemdisChatOptions options) => null;

    /// <summary>Checks the size of the response.</summary>
    /// <param name="candidate">The candidate.</param>
    /// <param name="options">The options snapshot of the request.</param>
    /// <returns>A rejection, or <see langword="null"/> when this check does not object.</returns>
    protected virtual ChatAdmissionDecision? CheckSize(ChatAdmissionCandidate candidate, SemdisChatOptions options) => null;

    /// <summary>Checks that the response is not empty.</summary>
    /// <param name="candidate">The candidate.</param>
    /// <param name="options">The options snapshot of the request.</param>
    /// <returns>A rejection, or <see langword="null"/> when this check does not object.</returns>
    protected virtual ChatAdmissionDecision? CheckEmpty(ChatAdmissionCandidate candidate, SemdisChatOptions options) => null;
}
