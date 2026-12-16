namespace Semdis;

/// <summary>Switches for the built-in bypass rules. <see langword="true"/> means the rule is active. Disabling one is allowed but logged as a warning.</summary>
public sealed class SemdisChatBypassToggles
{
    /// <summary>Gets or sets a value indicating whether requests with tools or a tool mode bypass.</summary>
    public bool Tools { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether non-text content bypasses.</summary>
    public bool NonTextContent { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether a conversation id bypasses.</summary>
    public bool ConversationId { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether multi-turn history bypasses.</summary>
    public bool MultiTurn { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether a temperature above the maximum bypasses.</summary>
    public bool Temperature { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether a raw representation factory bypasses.</summary>
    public bool RawRepresentation { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether untrusted additional properties bypass.</summary>
    public bool UnknownAdditionalProperties { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether background responses and continuation tokens bypass.</summary>
    public bool BackgroundResponses { get; set; } = true;


    internal IEnumerable<string> Disabled()
    {
        if (!Tools)
        {
            yield return nameof(Tools);
        }

        if (!NonTextContent)
        {
            yield return nameof(NonTextContent);
        }

        if (!ConversationId)
        {
            yield return nameof(ConversationId);
        }

        if (!MultiTurn)
        {
            yield return nameof(MultiTurn);
        }

        if (!Temperature)
        {
            yield return nameof(Temperature);
        }

        if (!RawRepresentation)
        {
            yield return nameof(RawRepresentation);
        }

        if (!UnknownAdditionalProperties)
        {
            yield return nameof(UnknownAdditionalProperties);
        }

        if (!BackgroundResponses)
        {
            yield return nameof(BackgroundResponses);
        }
    }
}
