using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Admission;

/// <summary>What the admission policy sees of a completed provider response. Never the text itself.</summary>
/// <param name="FinishReason">The finish reason, if reported.</param>
/// <param name="HasNonTextContent">Whether any content other than text (reasoning and usage excepted) was present.</param>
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
    bool HasAssistantMessage);
