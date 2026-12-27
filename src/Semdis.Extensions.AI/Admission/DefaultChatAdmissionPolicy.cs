using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Admission;

/// <summary>The default policy: only a complete, finished, text-only, single assistant message of bounded size is stored.</summary>
public class DefaultChatAdmissionPolicy : ChatAdmissionPolicyBase
{
    /// <summary>The code of a rejection because the response is too large.</summary>
    public const string TooLargeCode = ChatConstants.Codes.Admission.TooLarge;

    /// <summary>Gets the shared instance.</summary>
    public static DefaultChatAdmissionPolicy Instance { get; } = new();

    /// <inheritdoc/>
    protected override ChatAdmissionDecision? CheckFinishReason(ChatAdmissionCandidate candidate, SemdisChatOptions options)
    {
        if (candidate.FinishReason is { } reason)
        {
            if (reason != ChatFinishReason.Stop)
            {
                return ChatAdmissionDecision.Reject(ChatConstants.Codes.Admission.FinishReason);
            }
        }
        else if (options.RequireFinishReasonStop)
        {
            return ChatAdmissionDecision.Reject(ChatConstants.Codes.Admission.FinishReasonMissing);
        }

        return null;
    }

    /// <inheritdoc/>
    protected override ChatAdmissionDecision? CheckAssistantMessage(ChatAdmissionCandidate candidate, SemdisChatOptions options) =>
        candidate.HasAssistantMessage ? null : ChatAdmissionDecision.Reject(ChatConstants.Codes.Admission.NoSingleAssistantMessage);

    /// <inheritdoc/>
    protected override ChatAdmissionDecision? CheckContent(ChatAdmissionCandidate candidate, SemdisChatOptions options)
    {
        if (candidate.HasUnsupportedCitation)
        {
            return ChatAdmissionDecision.Reject(ChatConstants.Codes.Admission.UnsupportedCitation);
        }

        if (candidate.HasNonTextContent)
        {
            return ChatAdmissionDecision.Reject(ChatConstants.Codes.Admission.NonText);
        }

        if (candidate.HasContinuationToken)
        {
            return ChatAdmissionDecision.Reject(ChatConstants.Codes.Admission.ContinuationToken);
        }

        if (candidate.HasConversationId)
        {
            return ChatAdmissionDecision.Reject(ChatConstants.Codes.Admission.ConversationId);
        }

        return candidate.BackgroundRequested ? ChatAdmissionDecision.Reject(ChatConstants.Codes.Admission.Background) : null;
    }

    /// <inheritdoc/>
    protected override ChatAdmissionDecision? CheckSize(ChatAdmissionCandidate candidate, SemdisChatOptions options) =>
        candidate.Truncated || candidate.TextLength > options.MaxAdmitChars ? ChatAdmissionDecision.Reject(TooLargeCode) : null;

    /// <inheritdoc/>
    protected override ChatAdmissionDecision? CheckEmpty(ChatAdmissionCandidate candidate, SemdisChatOptions options) =>
        candidate.TextLength <= 0 ? ChatAdmissionDecision.Reject(ChatConstants.Codes.Admission.Empty) : null;
}
