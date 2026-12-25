using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Admission;

/// <summary>What the admission policy sees of a completed provider response. Never the text itself.</summary>
/// <param name="FinishReason">The finish reason, if reported.</param>
/// <param name="HasNonTextContent">Whether any content other than plain text (reasoning and usage excepted) was present. Text with annotations counts as non-text, except for citations when the cache saves sources.</param>
/// <param name="HasContinuationToken">Whether the response carries a continuation token.</param>
/// <param name="BackgroundRequested">Whether background responses were requested.</param>
/// <param name="TextLength">The length of the response text, in characters.</param>
/// <param name="Truncated">Whether the text was not fully buffered (streaming accumulation cap).</param>
/// <param name="HasAssistantMessage">Whether the response is exactly one assistant message.</param>
public readonly record struct ChatAdmissionCandidate(
    ChatFinishReason? FinishReason,
    bool HasNonTextContent,
    bool HasContinuationToken,
    bool BackgroundRequested,
    int TextLength,
    bool Truncated,
    bool HasAssistantMessage)
{
    /// <summary>Gets a value indicating whether the provider keeps the conversation and returned its id. A replayed answer could not carry a valid one, so the caller's next turn would lose its history.</summary>
    public bool HasConversationId { get; init; }

    /// <summary>
    /// Gets a value indicating whether the cache saves sources, but the text has an annotation that cannot be saved as one: it is not a citation, names neither a file nor a link,
    /// points outside the text, or there are more of them than any cache saves. <see cref="HasNonTextContent"/> is then <see langword="true"/> as well.
    /// </summary>
    public bool HasUnsupportedCitation { get; init; }
}
