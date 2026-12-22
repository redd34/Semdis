using System.Text;
using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Interfaces;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>Accumulates a stream on the side, without altering it, so a clean completion can be admitted. Reusable for replay and trace export.</summary>
/// <param name="maxChars">The most text to keep. Past it the accumulator is truncated and keeps nothing.</param>
public class StreamAccumulator(int maxChars) : IStreamAccumulator
{
    private readonly StringBuilder _text = new();
    private string? _firstMessageId;
    private bool _multipleMessages;
    private bool _hasContent;

    /// <inheritdoc/>
    public int Updates { get; private set; }

    /// <inheritdoc/>
    public bool Truncated { get; private set; }

    /// <inheritdoc/>
    public bool HasNonText { get; private set; }

    /// <inheritdoc/>
    public bool HasContinuationToken { get; private set; }

    /// <inheritdoc/>
    public bool HasConversationId { get; private set; }

    /// <inheritdoc/>
    public bool OtherRole { get; private set; }

    /// <inheritdoc/>
    public ChatFinishReason? FinishReason { get; private set; }

    /// <inheritdoc/>
    public long? InputTokens { get; private set; }

    /// <inheritdoc/>
    public long? OutputTokens { get; private set; }

    /// <inheritdoc/>
    public string? ModelId { get; private set; }

    /// <inheritdoc/>
    public int TextLength => _hasContent ? _text.Length : 0;

    /// <inheritdoc/>
    public bool HasAssistantMessage => Updates > 0 && !OtherRole && !_multipleMessages;

    /// <inheritdoc/>
    public void Add(ChatResponseUpdate update)
    {
        Updates++;
        if (update.Role is { } role && role != ChatRole.Assistant)
        {
            OtherRole = true;
        }

        if (update.MessageId is { } id)
        {
            _firstMessageId ??= id;
            if (!string.Equals(_firstMessageId, id, StringComparison.Ordinal))
            {
                _multipleMessages = true;
            }
        }

        if (update.FinishReason is { } finish)
        {
            FinishReason = finish;
        }

        if (update.ContinuationToken is not null)
        {
            HasContinuationToken = true;
        }

        HasConversationId |= update.ConversationId is not null;
        ModelId ??= update.ModelId;
        if (update.Contents is null)
        {
            return;
        }

        foreach (AIContent content in update.Contents)
        {
            switch (content)
            {
                case TextContent text:
                    HasNonText |= text.Annotations is { Count: > 0 };
                    Append(text.Text);
                    break;
                case UsageContent usage:
                    InputTokens = Sum(InputTokens, usage.Details?.InputTokenCount);
                    OutputTokens = Sum(OutputTokens, usage.Details?.OutputTokenCount);
                    break;
                case TextReasoningContent:
                    break;
                default:
                    HasNonText = true;
                    break;
            }
        }
    }

    /// <inheritdoc/>
    public void Poison() => Truncated = true;

    /// <inheritdoc/>
    public string Text() => _text.ToString();

    private static long? Sum(long? left, long? right)
    {
        if (left is null)
        {
            return right;
        }

        return right is null ? left : left + right;
    }

    private void Append(string? text)
    {
        if (string.IsNullOrEmpty(text) || Truncated)
        {
            return;
        }

        if (_text.Length + text.Length > maxChars)
        {
            Truncated = true;
            _text.Clear();
            return;
        }

        _hasContent |= !string.IsNullOrWhiteSpace(text);
        _text.Append(text);
    }
}
