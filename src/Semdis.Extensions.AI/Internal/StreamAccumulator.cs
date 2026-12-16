using System.Text;
using Microsoft.Extensions.AI;

namespace Semdis;

/// <summary>Accumulates a stream on the side, without altering it, so a clean completion can be admitted. Reusable for replay and trace export.</summary>
internal sealed class StreamAccumulator(int maxChars)
{
    private readonly StringBuilder _text = new();
    private string? _firstMessageId;
    private bool _multipleMessages;
    private bool _hasContent;

    public int Updates { get; private set; }

    public bool Truncated { get; private set; }

    public bool HasNonText { get; private set; }

    public bool HasContinuationToken { get; private set; }

    public bool OtherRole { get; private set; }

    public ChatFinishReason? FinishReason { get; private set; }

    public long? InputTokens { get; private set; }

    public long? OutputTokens { get; private set; }

    public string? ModelId { get; private set; }

    public int TextLength => _hasContent ? _text.Length : 0;

    public bool HasAssistantMessage => Updates > 0 && !OtherRole && !_multipleMessages;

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

    public void Poison() => Truncated = true;

    public string Text() => _text.ToString();

    private static long? Sum(long? left, long? right) => left is null ? right : right is null ? left : left + right;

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
