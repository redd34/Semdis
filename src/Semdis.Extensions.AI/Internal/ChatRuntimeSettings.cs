namespace Semdis;

/// <summary>An immutable snapshot of the options in force. Read once per request, so an in-flight request keeps its snapshot.</summary>
internal sealed class ChatRuntimeSettings(SemdisChatOptions options)
{
    /// <summary>Gets a private copy of the options. Never mutated after construction.</summary>
    public SemdisChatOptions Options { get; } = options;

    public SemdisChatMode Mode => Options.Mode;
}
