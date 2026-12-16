using Microsoft.Extensions.AI;

namespace Semdis;

/// <summary>The default policy: only a complete, finished, text-only, single assistant message of bounded size is stored.</summary>
public sealed class DefaultChatAdmissionPolicy : IChatAdmissionPolicy
{
    /// <summary>The code of a rejection because the response is too large.</summary>
    public const string TooLargeCode = "too_large";

    /// <summary>Gets the shared instance.</summary>
    public static DefaultChatAdmissionPolicy Instance { get; } = new();

    /// <inheritdoc/>
    public ChatAdmissionDecision Evaluate(ChatAdmissionCandidate candidate, SemdisChatOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (candidate.FinishReason is { } reason)
        {
            if (reason != ChatFinishReason.Stop)
            {
                return ChatAdmissionDecision.Reject("finish_reason");
            }
        }
        else if (options.RequireFinishReasonStop)
        {
            return ChatAdmissionDecision.Reject("finish_reason_missing");
        }

        if (!candidate.HasAssistantMessage)
        {
            return ChatAdmissionDecision.Reject("no_single_assistant_message");
        }

        if (candidate.HasNonTextContent)
        {
            return ChatAdmissionDecision.Reject("non_text");
        }

        if (candidate.HasContinuationToken)
        {
            return ChatAdmissionDecision.Reject("continuation_token");
        }

        if (candidate.BackgroundRequested)
        {
            return ChatAdmissionDecision.Reject("background");
        }

        if (candidate.Truncated || candidate.TextLength > options.MaxAdmitChars)
        {
            return ChatAdmissionDecision.Reject(TooLargeCode);
        }

        return candidate.TextLength <= 0 ? ChatAdmissionDecision.Reject("empty") : ChatAdmissionDecision.Allow;
    }
}
