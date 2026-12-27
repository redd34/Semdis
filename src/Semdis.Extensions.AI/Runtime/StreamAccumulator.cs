using System.Text;
using Microsoft.Extensions.AI;
using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Interfaces;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>Accumulates a stream on the side, without altering it, so a clean completion can be admitted. Reusable for replay and trace export.</summary>
/// <param name="maxChars">The most text to keep. Past it the accumulator is truncated and keeps nothing.</param>
/// <param name="keepSources">Whether the cache saves sources. When it does not, text with citations counts as non-text.</param>
public class StreamAccumulator(int maxChars, bool keepSources) : IStreamAccumulator
{
    private readonly CitationReader _citations = new(keepSources);
    private readonly StringBuilder _text = new();
    private string? _firstMessageId;
    private bool _multipleMessages;
    private bool _hasContent;

    /// <summary>Initializes a new instance of the <see cref="StreamAccumulator"/> class for a cache that saves no sources.</summary>
    /// <param name="maxChars">The most text to keep. Past it the accumulator is truncated and keeps nothing.</param>
    public StreamAccumulator(int maxChars)
        : this(maxChars, keepSources: false)
    {
    }

    /// <inheritdoc/>
    public int Updates { get; private set; }

    /// <inheritdoc/>
    public bool Truncated { get; private set; }

    /// <inheritdoc/>
    public bool HasNonText { get; private set; }

    /// <inheritdoc/>
    public bool HasUnsupportedCitation => keepSources && !Truncated && !_citations.Fits(_text.Length);

    /// <inheritdoc/>
    public IReadOnlyList<CachedSource>? Sources => _citations.Finish(_text.Length);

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
                    AddCitations(text);
                    Append(text.Text);
                    break;
                case UsageContent usage:
                    InputTokens = Sum(InputTokens, usage.Details?.InputTokenCount);
                    OutputTokens = Sum(OutputTokens, usage.Details?.OutputTokenCount);
                    break;
                case TextReasoningContent:
                    break;
                case { } bare when CitationReader.CarriesOnlyCitations(bare):
                    AddCitations(bare);
                    break;
                default:
                    HasNonText = true;
                    break;
            }
        }
    }

    /// <inheritdoc/>
    public void Poison()
    {
        Truncated = true;
        _citations.GiveUp();
    }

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

    private void AddCitations(AIContent content)
    {
        if (!Truncated)
        {
            _citations.Add(content, _text.Length);
            HasNonText |= _citations.Unsupported;
        }
    }

    private void Append(string? text)
    {
        if (string.IsNullOrEmpty(text) || Truncated)
        {
            return;
        }

        if (_text.Length + text.Length > maxChars)
        {
            Poison();
            _text.Clear();
            return;
        }

        _hasContent |= !string.IsNullOrWhiteSpace(text);
        _text.Append(text);
    }
}
