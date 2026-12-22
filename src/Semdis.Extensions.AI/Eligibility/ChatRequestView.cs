using System.Text;
using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Eligibility;

/// <summary>
/// A read-only, per-request view of a chat call. It is built once, must not be retained after the call and must not be mutated.
/// </summary>
public class ChatRequestView
{
    /// <summary>Initializes a new instance of the <see cref="ChatRequestView"/> class. It never throws on malformed content: a malformed shape leaves <see cref="Question"/> null.</summary>
    /// <param name="cacheName">The cache name.</param>
    /// <param name="messages">The messages.</param>
    /// <param name="options">The chat options, if any.</param>
    /// <param name="clientMetadata">The inner client metadata, if any.</param>
    /// <param name="isStreaming">Whether this is a streaming call.</param>
    /// <param name="settings">The options snapshot in force for this request.</param>
    public ChatRequestView(string cacheName, IReadOnlyList<ChatMessage> messages, ChatOptions? options, ChatClientMetadata? clientMetadata, bool isStreaming, SemdisChatOptions settings)
    {
        ArgumentNullException.ThrowIfNull(cacheName);
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(settings);
        CacheName = cacheName;
        Messages = messages;
        Options = options;
        ClientMetadata = clientMetadata;
        IsStreaming = isStreaming;
        Settings = settings;
        ModelId = options?.ModelId ?? clientMetadata?.DefaultModelId;

        var system = new List<string>();
        int userIndex = -1;
        for (int i = 0; i < messages.Count; i++)
        {
            ChatMessage? message = messages[i];
            if (message is null)
            {
                continue;
            }

            if (IsSystemRole(message.Role))
            {
                system.Add(TextOf(message));
            }
            else if (message.Role == ChatRole.User)
            {
                userIndex = i;
            }
        }

        SystemTexts = system;
        QuestionMessageIndex = userIndex;
        Question = userIndex >= 0 ? TextOf(messages[userIndex]) : null;
    }

    /// <summary>Gets the cache name.</summary>
    public string CacheName { get; }

    /// <summary>Gets the messages exactly as the caller supplied them.</summary>
    public IReadOnlyList<ChatMessage> Messages { get; }

    /// <summary>Gets the chat options, if any. Treat as read-only.</summary>
    public ChatOptions? Options { get; }

    /// <summary>Gets the inner client metadata, if the inner client reports any.</summary>
    public ChatClientMetadata? ClientMetadata { get; }

    /// <summary>Gets the model id: <c>Options.ModelId</c> or else the client's default model.</summary>
    public string? ModelId { get; }

    /// <summary>
    /// Gets the question: the text of the user message, or the part of it the question selector chose (<see cref="Interfaces.ISemdisChatBuilder.UseQuestionSelector"/>).
    /// Only meaningful for single-turn text requests (the built-in rules bypass anything else).
    /// </summary>
    public string? Question { get; private set; }

    /// <summary>Gets the text of every system and developer message, in order.</summary>
    public IReadOnlyList<string> SystemTexts { get; }

    /// <summary>Gets a value indicating whether this is a streaming call.</summary>
    public bool IsStreaming { get; }

    /// <summary>Gets the options snapshot in force for this request.</summary>
    public SemdisChatOptions Settings { get; }

    internal int QuestionMessageIndex { get; }

    // The user message text around the selected question; null when no part was selected. It belongs in the request context: see ChatRuntime.
    internal (string Before, string After)? AroundQuestion { get; private set; }

    // Set by the unknown options rule, for the setup warning: property names only, never values.
    internal IReadOnlyList<string>? RefusedOptions { get; set; }

    // Narrows the question to a part of the user message. Throws for a range outside the text. The two sides are kept, so no text is lost from the comparison.
    internal void SelectQuestion(Range range)
    {
        string text = Question ?? string.Empty;
        (int start, int length) = range.GetOffsetAndLength(text.Length);
        AroundQuestion = (text[..start], text[(start + length)..]);
        Question = text.Substring(start, length);
    }

    // For a request without a selected question: the whole text may hold private context, and Question may be captured.
    internal void ClearQuestion() => Question = null;

    /// <summary>Determines whether a role is a system or developer role.</summary>
    /// <param name="role">The role.</param>
    /// <returns><see langword="true"/> for system and developer.</returns>
    internal static bool IsSystemRole(ChatRole role) =>
        role == ChatRole.System || string.Equals(role.Value, ChatConstants.Roles.SystemRoleNames[1], StringComparison.OrdinalIgnoreCase);

    private static string TextOf(ChatMessage message)
    {
        if (message.Contents is null || message.Contents.Count == 0)
        {
            return string.Empty;
        }

        StringBuilder? builder = null;
        string? single = null;
        foreach (AIContent content in message.Contents)
        {
            if (content is TextContent text && text.Text is { Length: > 0 } value)
            {
                if (single is null)
                {
                    single = value;
                }
                else
                {
                    builder ??= new StringBuilder(single);
                    builder.Append(value);
                }
            }
        }

        return builder?.ToString() ?? single ?? string.Empty;
    }
}
