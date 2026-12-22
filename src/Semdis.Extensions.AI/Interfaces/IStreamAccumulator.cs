using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>Accumulates a stream on the side, without altering it, so a clean completion can be admitted.</summary>
public interface IStreamAccumulator
{
    /// <summary>Gets the number of updates added.</summary>
    int Updates { get; }

    /// <summary>Gets a value indicating whether the text did not fit the buffer cap or the accumulator was poisoned.</summary>
    bool Truncated { get; }

    /// <summary>Gets a value indicating whether any content other than plain text, reasoning and usage was seen. Text with annotations counts.</summary>
    bool HasNonText { get; }

    /// <summary>Gets a value indicating whether any update carried a continuation token.</summary>
    bool HasContinuationToken { get; }

    /// <summary>Gets a value indicating whether any update carried a conversation id.</summary>
    bool HasConversationId { get; }

    /// <summary>Gets a value indicating whether any update had a role other than assistant.</summary>
    bool OtherRole { get; }

    /// <summary>Gets the last finish reason, if any.</summary>
    ChatFinishReason? FinishReason { get; }

    /// <summary>Gets the summed input tokens, if reported.</summary>
    long? InputTokens { get; }

    /// <summary>Gets the summed output tokens, if reported.</summary>
    long? OutputTokens { get; }

    /// <summary>Gets the model id of the first update that carried one.</summary>
    string? ModelId { get; }

    /// <summary>Gets the length of the accumulated text, or zero when it is blank.</summary>
    int TextLength { get; }

    /// <summary>Gets a value indicating whether the stream looks like exactly one assistant message.</summary>
    bool HasAssistantMessage { get; }

    /// <summary>Adds an update.</summary>
    /// <param name="update">The update.</param>
    void Add(ChatResponseUpdate update);

    /// <summary>Marks the accumulation as unusable, so nothing is admitted.</summary>
    void Poison();

    /// <summary>Gets the accumulated text.</summary>
    /// <returns>The text.</returns>
    string Text();
}
